#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk : FieldHud.IOrders
    {
        // As with Standing orders, the displayed state comes only from our
        // authoritative view. Requests never move or duplicate a resident.
        private bool utilitiesOpen;
        private int shelterId, wreckId;

        private void ToggleUtilities()
        {
            campusOpen=tacticsOpen=false;
            if(!CanCommand) return;
            utilitiesOpen=!utilitiesOpen;
            crossingsOpen=rosterOpen=ordersOpen=clean=dragging=false;
            painted=Sheet.None;
            if(!utilitiesOpen || view==null) return;
            foreach(var c in view.Units)
                if(IsShelter(view,c) && selected.Contains(c.Id)) { shelterId=c.Id; break; }
        }

        private static bool IsShelter(DuelView v, Contact? u) => u!=null && u.Seat==v.Seat &&
            RidgeShelter.ReadyPost(u);

        void FieldHud.IOrders.Issue(Directive d)
        {
            if(!utilitiesOpen || !CanCommand || view==null || !RidgeStanding.Valid(d.Action,d.Unit,d.X,d.Y)) return;
            var v=view;
            if (d.Action==Maneuver.Grid && d.Unit!=0)
            {
                var site=RidgeSelection.Find(v,d.Unit);
                if (!v.Layout.WorldScale || site==null || site.Seat!=v.Seat || !selected.Contains(d.Unit) ||
                    site.BuildTicks!=0 || !RidgeGrid.CanPrioritize(site.Kind)) return;
            }
            if(d.Action!=Maneuver.Grid)
            {
                var actor=RidgeSelection.Find(v,d.Unit);
                if(actor==null || actor.Seat!=v.Seat || actor.Health<=0) return;
                if(d.Action==Maneuver.Recover)
                {
                    if(!selected.Contains(d.Unit) || !RidgeWreckRecovery.Allows(v,d)) return;
                }
                else if(!IsShelter(v,RidgeSelection.Find(v,d.Action==Maneuver.Shelter ? d.X : d.Unit))) return;
                else if(d.Action==Maneuver.Shelter)
                {
                    var host=RidgeSelection.Find(v,d.X)!;
                    if(!selected.Contains(d.Unit) || actor.BoardingId!=0 || !RidgeShelter.CanBoard(actor.Kind,host.Kind) ||
                        RidgeShelter.Available(v,host)==0)
                    { Notice("Boarding unavailable. Check the crew and open bunks."); return; }
                }
                else if(d.Action==Maneuver.Evacuate && !v.Residents.Exists(r=>r.Host==d.Unit &&
                    !r.Leaving && (d.X==0 || r.Id==d.X))) return;
            }
            if(!SendField(d)) return;
            if(planning) { PlannedNotice(); return; }
            recoveryNotice=null;
            if(d.Action!=Maneuver.Recover)
            {
                Acknowledge(d.Action switch
                {
                    Maneuver.Grid=>"Grid priority sent.",
                    Maneuver.Shelter=>$"Boarding order sent to #{d.Unit}.",
                    Maneuver.HoldPost=>d.X==0 ? $"Release requested at site #{d.Unit}." : $"Hold requested at site #{d.Unit}.",
                    _=>$"Exit order sent to site #{d.Unit}."
                });
                return;
            }
            // The request has passed local checks only. Commands can be
            // refused, or the next snapshot can skip the entire assignment.
            recoveryClaim=d;
            recoveryWreck=v.Wrecks.Find(w=>w.Id==d.X);
            recoveryAssigned=false;
            recoveryHighest=0;
            foreach(var c in v.Units) if(c.Seat==v.Seat)
            {
                recoveryHighest=Math.Max(recoveryHighest,c.Id);
                foreach(var job in c.Jobs) recoveryHighest=Math.Max(recoveryHighest,job.DonorId);
            }
            foreach(var r in v.Residents) recoveryHighest=Math.Max(recoveryHighest,r.Id);
            Acknowledge(d.Y==1 ? $"Rebuild requested at wreck #{d.X}." : $"Scrap pickup requested at wreck #{d.X}.");
            recoveryNotice=message;
        }

        private string? recoveryNotice;
        private Directive recoveryClaim;
        private Wreck recoveryWreck;
        private int recoveryHighest;
        private bool recoveryAssigned;

        private void ObserveRecovery(DuelView v)
        {
            // Never displace a later order, selection warning or network error.
            if(recoveryNotice==null) return;
            if(!ReferenceEquals(message,recoveryNotice)) { recoveryNotice=null; return; }
            var d=recoveryClaim;
            var worker=RidgeSelection.Find(v,d.Unit);
            var w=recoveryWreck;
            bool visible=false;
            foreach(var p in v.Wrecks) if(p.Id==w.Id) { visible=true; break; }
            bool rebuild=d.Y==1;
            if(worker!=null && worker.Seat==v.Seat && worker.WreckId==w.Id &&
                worker.Capturing==rebuild && visible)
            {
                if(!recoveryAssigned)
                {
                    recoveryAssigned=true;
                    recoveryNotice=message=rebuild ? $"Worker #{d.Unit} assigned to rebuild wreck #{w.Id}."
                        : $"Worker #{d.Unit} assigned to strip wreck #{w.Id}.";
                }
                return;
            }
            // A rival can win the claim or sight can be lost. Disappearance
            // or a debit alone cannot establish success. Only name an actual
            // new friendly hull reported at the original assembly position.
            string? result=null;
            if(rebuild && !visible)
            {
                foreach(var c in v.Units)
                    if(c.Seat==v.Seat && c.Kind==w.Kind && c.Id>recoveryHighest &&
                       c.Health>0 && c.X==w.X && c.Y==w.Y)
                    {
                        result=$"Rebuilt {RidgeOrders.Name(c.Kind)} #{c.Id}   ·   {c.Health}/{c.Maximum} HP";
                        break;
                    }
            }
            if(!rebuild && worker!=null && worker.Seat==v.Seat && worker.Scrap>0)
                result=$"Worker #{d.Unit} carrying {worker.Scrap} scrap.";
            if(result!=null)
            {
                message=result;
                until=Time.unscaledTime+2;
                recoveryNotice=null;
                return;
            }
            if(!visible || recoveryAssigned || worker==null || Time.unscaledTime>=until)
            {
                recoveryNotice=null;
                message="";
                until=0;
            }
        }

        private static string UtilityHold(byte reason) => reason==RidgeGrid.Compute ? "compute" :
            reason==RidgeGrid.Power ? "power" : "power and compute";

        private static string GridModeName(int mode)=>mode==RidgeGrid.First ? "First" :
            mode==RidgeGrid.Suspended ? "Suspended" : "Normal";

        internal static readonly Rect ServicesCard=new(16,119,554,461);
        internal static Rect SiteGridCard(bool working)=>new(ServicesCard.xMax+8,ServicesCard.y,313,working ? 115 : 65);

        private Contact? PrioritySite(DuelView v)
        {
            if(selected.Count==1)
                foreach(int id in selected)
                    if(RidgeSelection.Find(v,id) is Contact u && u.Seat==v.Seat && u.BuildTicks==0 &&
                        RidgeGrid.CanPrioritize(u.Kind)) return u;
            return null;
        }

        private void SiteGrid(DuelView v)
        {
            var site=PrioritySite(v);
            ui.Surface(SiteGridCard(site!=null));
            if (site==null)
            {
                ui.Fit(new Rect(590,125,289,23),"SITE PRIORITY",15,Mint,true);
                ui.Fit(new Rect(590,150,289,26),"Pick a working producer or tower.",14,Quiet);
                return;
            }
            int id=site.Id;
            ui.Fit(new Rect(590,125,289,24),$"{RidgeTitle(site.Kind,v.Own)} #{id}   /   Grid priority",16,Mint,true);
            void Mode(int index,int value) => ui.Button(new Rect(590+index*97,155,93,33),GridModeName(value),
                this,new Directive(Maneuver.Grid,id,value),active:site.GridMode==value,size:14);
            Mode(0,RidgeGrid.Normal);
            Mode(1,RidgeGrid.First);
            Mode(2,RidgeGrid.Suspended);
            ui.Fit(new Rect(590,194,289,30),"Suspension holds paid work at this site.",14,Quiet);
        }

        private void Utilities(DuelView v)
        {
            ObserveRecovery(v);
            Contact? blocked=null,post=null,first=null,next=null;
            int sites=0;
            foreach(var u in v.Units)
            {
                if(u.Seat!=v.Seat) continue;
                if(u.GridHeld!=0 || u.BlockedExit || u.Evacuating)
                    if(blocked==null || u.BlockedExit) blocked=u;
                if(IsShelter(v,u))
                {
                    first??=u; sites++;
                    if(post!=null && next==null) next=u;
                    if(u.Id==shelterId) post=u;
                }
            }
            string alert=blocked==null ? "" : blocked.BlockedExit ? "Exit blocked" :
                blocked.Evacuating ? "Evacuating" : blocked.GridMode==RidgeGrid.Suspended ?
                    "Suspended by order" : "Needs "+UtilityHold(blocked.GridHeld);
            string status=blocked==null || blocked.BlockedExit || blocked.Evacuating || blocked.GridMode==RidgeGrid.Suspended ? alert :
                blocked.GridHeld==RidgeGrid.Power ? "Low power" :
                blocked.GridHeld==RidgeGrid.Compute ? "Low compute" : "Power + compute";
            CommandTab(CommandTool.Services,Shortcut(RidgeKey.Utilities),"Services",ToggleUtilities,utilitiesOpen,status,blocked!=null);
            if(!utilitiesOpen) return;
            if (v.Layout.WorldScale) SiteGrid(v);
            ui.Card(ServicesCard);
            void Line(int y,string text,Color tint,int size=16,bool bold=false) =>
                ui.Text(new Rect(30,y,526,24),text,size,tint,bold);
            Line(127,$"Power  {v.PowerUsed}/{v.PowerSupply} MW  ·  need {v.PowerDemand}      Compute  {v.ComputeUsed}/{v.ComputeSupply}  ·  need {v.ComputeDemand}",White,17,true);
            void Priority(int slot,string label,int priority) =>
                ui.Button(new Rect(30+slot*176,158,170,33),label,
                    this,new Directive(Maneuver.Grid,0,priority),active:v.GridPriority==priority,size:15);
            Priority(0,"Production first",RidgeGrid.Production);
            Priority(1,"Research first",RidgeGrid.Research);
            Priority(2,"Defence first",RidgeGrid.Defence);
            if(blocked==null) Line(195,"When supply falls short, paid jobs wait and keep their progress.",Quiet,15);
            else
            {
                int id=blocked.Id;
                ui.Button(new Rect(30,195,522,28),$"#{id}    {alert}    ·    Select site",()=>SelectContact(id),size:14,
                    binding:new HudTarget(id));
            }
            if(post==null)
            {
                post=first;
                if(post!=null) foreach(var c in v.Units)
                    if(c!=post && IsShelter(v,c)) { next=c; break; }
            }
            next??=first;
            if(post!=null)
            {
                int host=shelterId=post.Id, nextId=next?.Id??host;
                int count=0,armed=0,inbound=0;
                int toBoard=0;
                foreach(var c in v.Units)
                {
                    if(c.Seat!=v.Seat) continue;
                    if(c.BoardingId==host) inbound++;
                    else if(toBoard==0 && c.BoardingId==0 && c.Health>0 && selected.Contains(c.Id) &&
                        RidgeShelter.CanBoard(c.Kind,post.Kind)) toBoard=c.Id;
                }
                foreach(var r in v.Residents) if(r.Host==host)
                {
                    count++; if(RidgeShelter.ProvidesCover(r.Kind,v.Own,v.HomeWorks)) armed++;
                }
                Line(232,$"Shelter   {RidgeTitle(post.Kind,v.Own)} #{host}    {count}/{v.Config.Bunks}    ·    {inbound} inbound",White,16,true);
                ui.Button(new Rect(427,228,125,33),"Next site",()=>shelterId=nextId,enabled:sites>1,size:15,
                    binding:new HudTarget(host,target:nextId));
                bool hold=post.HoldPost;
                ui.Button(new Rect(30,267,170,36),toBoard>0 ? $"Board #{toBoard}" : "Select a unit",
                    this,new Directive(Maneuver.Shelter,toBoard,host),
                    enabled:toBoard>0 && RidgeShelter.Available(v,post,count,inbound)>0,size:15);
                ui.Button(new Rect(206,267,170,36),hold ? "Release hold" : "Hold post",
                    this,new Directive(Maneuver.HoldPost,host,hold ? 0 : 1),active:hold,size:15);
                ui.Button(new Rect(382,267,170,36),"Evacuate all",
                    this,new Directive(Maneuver.Evacuate,host),enabled:count>0,size:15);
                Line(308,hold ? $"HOLD    ·    {RidgeShelter.Reduction(armed,v.Config)}% protection. Crews die if this site falls." :
                    $"Auto exit below {v.Config.EvacPercent}% HP. Hold so eligible crews defend the site.",hold ? Amber : Quiet,15);
                int slot=0;
                foreach(var r in v.Residents)
                {
                    if(r.Host!=host) continue;
                    int id=r.Id;
                    ui.Button(new Rect(30+slot%2*264,336+slot/2*30,258,28),
                        (r.Leaving ? "Leaving " : "Release ")+RidgeOrders.Name(r.Kind)+$" #{id}   {r.Health}/{r.Maximum}",
                        this,new Directive(Maneuver.Evacuate,host,id),enabled:!r.Leaving,size:14);
                    slot++;
                }
                if(slot==0) Line(345,toBoard>0 ? $"Board #{toBoard} to enter through a free entrance." :
                    "Select a unit on the field. Boarding takes it to a free entrance.",Quiet,15);
            }
            Line(457,$"Safe exits  {v.Evacuated}    ·    Lost inside  {v.LostCrew}    ·    Recovered alloy  {v.Salvaged}",Mint,15);
            if(v.Wrecks.Length==0)
            {
                Line(494,v.Config.SalvagePercent==0 ? "Scrap yield off. Reusable hulls can still be rebuilt." :
                    "No visible wrecks. Send a worker to recover scrap after a fight.",Quiet,15);
                Line(525,"Scrap goes to a depot. Payment follows delivery.",Quiet,15);
            }
            else
            {
                int i=v.Wrecks.FindIndex(w=>w.Id==wreckId);
                if(i<0) i=0;
                var w=v.Wrecks[i]; int id=wreckId=w.Id, nextScrap=v.Wrecks[(i+1)%v.Wrecks.Length].Id;
                var recovery=RidgeWreckRecovery.Preview(v,w,selected);
                int price=RidgeGrid.CaptureCost(v.Config.Price(w.Kind),v.Config);
                int rare=RidgeGrid.CaptureCost(v.Config.RareCost(w.Kind),v.Config);
                var capture=recovery.Rebuild;
                string note=recovery.Assigned?"Crew assigned":recovery.Carrier<=0?"Select an empty worker":!w.Reusable?"Stripped":
                    capture==Standby.Capacity?"Unit limit reached":capture==Standby.Research?"Needs training access":
                    capture==Standby.Budget?"Need more stock":
                    recovery.CanStrip && recovery.Carrier!=recovery.Builder?$"Strip #{recovery.Carrier} · Rebuild #{recovery.Builder}":
                    "Worker #"+recovery.Builder;
                ui.Fit(new Rect(30,482,424,22),$"{RidgeOrders.Name(w.Kind)} #{id}   ·   {w.Amount} scrap",15,White,true);
                ui.Fit(new Rect(454,482,97,22),$"{i+1}/{v.Wrecks.Length}",14,Quiet,align:TextAnchor.MiddleRight);
                ui.Fit(new Rect(30,504,521,22),note,15,recovery.CanRebuild ? Mint : White);
                const int row = 532;
                ui.Button(new Rect(30,row,112,37),"Next wreck",()=>wreckId=nextScrap,enabled:v.Wrecks.Length>1,size:14,
                    binding:new HudTarget(id,target:nextScrap));
                ui.Button(new Rect(149,row,145,37),"Strip one load",
                    this,new Directive(Maneuver.Recover,recovery.Carrier,id),enabled:recovery.CanStrip,size:14);
                ui.Button(new Rect(302,row,249,37),$"Rebuild   {price} alloy  {rare} rare",
                    this,new Directive(Maneuver.Recover,recovery.Builder,id,1),
                    enabled:recovery.CanRebuild,size:14);
            }
        }
    }
}
