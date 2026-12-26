#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool rosterOpen,rosterCrew;
        private int rosterTicket,rosterLineage,crewSelection,requestSite,requestedTicket;
        private int rosterSite,rosterFirst;
        private const int JobRows = 5;

        private void ToggleRoster()
        {
            campusOpen=tacticsOpen=false;
            var v=view;
            if (!CanCommand || v==null) return;
            CancelBuild();
            crossingsOpen=false;
            rosterOpen=!rosterOpen;
            utilitiesOpen=ordersOpen=clean=false;
            painted=Sheet.None;
            rosterSite=rosterFirst=rosterTicket=rosterLineage=crewSelection=requestSite=requestedTicket=0;
            rosterCrew=selected.Count==1 && v.Units.Exists(c=>c.Seat==v.Seat &&
                selected.Contains(c.Id) && c.Crew.Lineage>0);
        }

        private void RosterTab(bool crew)
        {
            if (!rosterOpen || !CanCommand) return;
            rosterCrew=crew;
            rosterSite=rosterFirst=rosterTicket=0;
            painted=Sheet.None;
        }

        private static bool ProductionSite(DuelView v,Contact? u) => u!=null && u.Seat==v.Seat &&
            u.Health>0 && u.BuildTicks==0 && RidgeEconomy.Trainer(u.Kind);

        private bool CancellationPlanned(int site,int ticket) =>
            plans.Exists(row=>row.Orders.Exists(d=>d.Action==Maneuver.CancelJob && d.Unit==site && d.X==ticket));

        // A repaint can outlive a deployment or a change of selection. Both
        // clicks must address the same paid ticket, never the new row at i.
        private void PickTicket(int site,Job quote,bool cancel)
        {
            var v=view;
            if (!rosterOpen || rosterCrew || v==null || !CanCommand || selected.Count!=1 ||
                !selected.Contains(site) || quote.Id<=0) return;
            var u=RidgeSelection.Find(v,site);
            if (u==null || !ProductionSite(v,u) || !u.Jobs.Exists(j=>j.Id==quote.Id &&
                j.Kind==quote.Kind && j.Alloy==quote.Alloy && j.Rare==quote.Rare && j.DonorId==quote.DonorId &&
                j.Returning==quote.Returning)) return;
            if (!cancel) { rosterTicket=quote.Id; painted=Sheet.None; return; }
            if (quote.Returning || rosterTicket!=quote.Id || CancellationPlanned(site,quote.Id)) return;
            if (!Send(new Directive(Maneuver.CancelJob,site,quote.Id))) return;
            requestedTicket=quote.Id;
            requestSite=site;
            rosterTicket=0;
            painted=Sheet.None;
            Acknowledge($"Cancellation requested for job #{quote.Id}.");
        }

        // Production, crews and crossings share the same row layout.
        internal static readonly Rect RosterCard=new(16,158,554,422);

        private void DrawRoster(DuelView v)
        {
            CommandTab(CommandTool.Roster,Shortcut(RidgeKey.Roster),"Crews",ToggleRoster,rosterOpen);
            if (!rosterOpen) return;
            ui.Card(RosterCard);
            ui.Button(new Rect(30,168,258,32),"Production",()=>RosterTab(false),active:!rosterCrew);
            ui.Button(new Rect(296,168,258,32),"Crews & honours",()=>RosterTab(true),active:rosterCrew);
            if (rosterCrew) CrewPage(v);
            else ProductionPage(v);
        }

        private void RosterLine(int y,string text,Color color,int size=15,bool bold=false,string compact="") =>
            CommandLine(new Rect(30,y,524,26),text,size,color,bold,compact);

        private static string JobTime(int ticks) => ticks>0 && ticks<Duel.Rate ?
            $"{ticks/(float)Duel.Rate:0.00} s" : $"{ticks/(float)Duel.Rate:0.0} s";

        private static string JobStage(DuelView v,Contact site,Job job,int slot)
        {
            if (slot!=0) return job.Returning ? "Return queued" : "Waiting";
            var held=RidgeOrderResult.Current(v,site.Id,job.Id).Reason;
            if (held==RidgeReason.Returning) return site.State==Work.Blocked ? "Return blocked" : $"Returning #{job.DonorId}";
            if (held==RidgeReason.Exit) return "Exit blocked";
            if (held==RidgeReason.Assembly) return "Assembly blocked";
            if (held==RidgeReason.Producer) return site.Detail.Offline ? "Offline" : "In service";
            if (held!=RidgeReason.None) return RidgeOrderResult.Describe(held).Status;
            if (site.Detail.Returning && Crossing.RidgeActions.FarHot(job.Kind)) return "Cooling";
            if (site.DeployTicks>0) return "Deploying   "+JobTime(site.DeployTicks);
            return "Training   "+JobTime(site.QueueTicks);
        }

        // Keep the selected ticket on screen as earlier jobs leave. With
        // longer queues the last row becomes navigation instead of drawing
        // over the refund controls. A page change clears any old selection.
        private int VisibleJobs(int host,ReportRows<Job> jobs)
        {
            if (rosterSite!=host)
            {
                rosterSite=host;
                rosterTicket=rosterFirst=0;
            }
            if (jobs.Length<=JobRows)
            {
                rosterFirst=0;
                return jobs.Length;
            }
            const int page = JobRows-1;
            int last=(jobs.Length-1)/page*page;
            int focus=rosterTicket>0 ? jobs.FindIndex(j=>j.Id==rosterTicket) : -1;
            rosterFirst=focus>=0 ? focus/page*page : Math.Min(rosterFirst,last);
            int start=rosterFirst, end=Math.Min(start+page,jobs.Length);
            void Page(float x,string label,int target)
            {
                ui.Button(new Rect(x,248+36*page,84,32),label,()=>
                {
                    if (!rosterOpen || rosterCrew || !CanCommand || selected.Count!=1 ||
                        !selected.Contains(host) || rosterSite!=host || rosterFirst!=start) return;
                    rosterFirst=target;
                    rosterTicket=0;
                    painted=Sheet.None;
                },enabled:target>=0 && target<=last && target!=start,size:14,binding:new HudTarget(host,start,target));
            }
            Page(30,"First",0);
            Page(120,"Previous",start-page);
            ui.Text(new Rect(210,248+36*page,164,32),$"{start+1}–{end} of {jobs.Length}",
                15,White,true,TextAnchor.MiddleCenter);
            Page(380,"Next",start+page);
            Page(470,"Last",last);
            return end;
        }

        private void ProductionPage(DuelView v)
        {
            Contact? first=null,site=null,next=null;
            foreach (var u in v.Units)
            {
                if (!ProductionSite(v,u)) continue;
                first??=u;
                if (site!=null) next??=u;
                if (selected.Count==1 && selected.Contains(u.Id)) site=u;
            }
            int id=(next??first)?.Id??0;
            ui.Button(new Rect(426,208,128,32),site==null ? "Select site" : "Next site",()=>
            {
                var now=view;
                if (!rosterOpen || rosterCrew || now==null || !CanCommand || !ProductionSite(now,RidgeSelection.Find(now,id))) return;
                rosterTicket=0;
                SelectContact(id);
                painted=Sheet.None;
            },enabled:id>0 && id!=site?.Id,size:15,binding:new HudTarget(id));
            if (site==null)
            {
                rosterSite=rosterFirst=rosterTicket=0;
                RosterLine(212,first==null ? "No completed production site." : "Choose one completed production site.",White);
                return;
            }
            int host=site.Id;
            var jobs=site.Jobs;
            string count=$"{jobs.Length}/{v.Config.QueueLimit} jobs";
            CommandLine(new Rect(30,212,390,26),$"{RidgeTitle(site.Kind,v.Own)} #{host}    ·    {count}",
                16,White,true,compact:$"#{host}    ·    {count}");
            Job picked=default;
            int end=VisibleJobs(host,jobs);
            for (int i=rosterFirst;i<end;i++)
            {
                Job job=jobs[i];
                bool focus=job.Id==rosterTicket;
                if (focus) picked=job;
                string stage=CancellationPlanned(host,job.Id) ? "Cancel planned" : JobStage(v,site,job,i);
                string role=job.DonorId>0 ? $"Refit #{job.DonorId}" : RidgeTitle(job.Kind,v.Own);
                string paid=job.DonorId>0 ? "No charge" : $"{job.Alloy} A   {job.Rare} R";
                ui.Button(new Rect(30,248+36*(i-rosterFirst),524,32),$"#{job.Id}   {role}     ·     {stage}     ·     {paid}",
                    ()=>PickTicket(host,job,false),active:focus,size:15,binding:new HudTarget(host,target:job.Id));
            }
            if (jobs.Length==0)
                RosterLine(252,RidgeAdvance.StudyAt(v,site).Id!=0 ? "Research in progress." : RidgeDesigns.Added(site.Kind) ?
                    $"Queue empty. Open Operations   {Shortcut(RidgeKey.Operations)}   to train here." : "Queue empty. Train a unit in the action bar.",Quiet);
            if (picked.Id==0)
            {
                rosterTicket=0;
                if (jobs.Length>0) RosterLine(430,"Choose a job to check its paid terms or cancel it.",Quiet);
            }
            else
            {
                RosterLine(430,$"Job #{picked.Id}    ·    Quoted training {JobTime(picked.Duration)}    ·    Deploy {JobTime(picked.DeployTicks)}",White);
                bool planned=CancellationPlanned(host,picked.Id);
                RosterLine(459,picked.Returning ? $"Crew #{picked.DonorId} needs a safe, clear exit." :
                    picked.DonorId>0 ? $"Cancel to return #{picked.DonorId} through a safe exit. No cash refund." :
                    $"Full refund    ·    {picked.Alloy} alloy    ·    {picked.Rare} rare",Amber);
                ui.Button(new Rect(30,492,244,36),picked.Returning ? "Returning" : planned ? "In plan" :
                    $"Cancel job #{picked.Id}",()=>PickTicket(host,picked,true),
                    enabled:CanCommand && !planned && !picked.Returning,size:15,binding:new HudTarget(host,target:picked.Id));
                if (site.Maintain>0) ui.Text(new Rect(286,492,268,36),"Standing orders may replace it.",14,Amber);
            }
            // A missing job also occurs on successful deployment. Only the
            // authority's matching receipt can confirm a refund or return.
            var ack=v.Cancelled;
            if (requestSite==host && ack.Id>0 && ack.Id==requestedTicket)
                RosterLine(537,ack.DonorId>0 ? $"Cancelled #{ack.Id}    ·    Return authorised for #{ack.DonorId}" :
                    $"Cancelled #{ack.Id}    ·    Refunded {ack.Alloy} alloy and {ack.Rare} rare",Mint,15,true);
            else RosterLine(537,"A = alloy    ·    R = rare    ·    An obstructed exit keeps the job.",Quiet,14);
        }

        private void CrewPage(DuelView v)
        {
            // Track the lineage through a new vehicle or a move indoors.
            // Selecting a sheltered crew selects its host, never a ghost unit.
            var entries=new List<(int Unit,int Host,Hull Kind,CrewInfo Crew,bool Leaving,int Health,int Maximum)>();
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.Health>0 && u.Crew.Lineage>0)
                    entries.Add((u.Id,0,u.Kind,u.Crew,false,u.Health,u.Maximum));
            foreach (var r in v.Residents)
                if (r.Health>0 && r.Crew.Lineage>0 && RidgeSelection.Find(v,r.Host) is Contact host &&
                    host.Seat==v.Seat && (host.Kind==Hull.Ferry || IsShelter(v,host)))
                    entries.Add((r.Id,r.Host,r.Kind,r.Crew,r.Leaving,r.Health,r.Maximum));
            if (entries.Count==0) RosterLine(212,"No active crews.",Quiet);
            else
            {
                int focus=0;
                if (selected.Count==1) foreach (int id in selected) focus=id;
                int index=entries.FindIndex(e=>focus==e.Unit);
                if (index<0 && (focus==0 || focus==crewSelection))
                    index=entries.FindIndex(e=>e.Crew.Lineage==rosterLineage);
                if (index<0) index=entries.FindIndex(e=>selected.Contains(e.Host) || selected.Contains(e.Unit));
                if (index<0) index=0;
                var current=entries[index];
                var info=current.Crew;
                rosterLineage=info.Lineage;
                crewSelection=focus;
                void Step(float x,string label,int shift)
                {
                    var item=entries[(index+shift+entries.Count)%entries.Count];
                    int lineage=item.Crew.Lineage;
                    ui.Button(new Rect(x,208,100,32),label,()=>
                    {
                        var now=view;
                        if (!rosterOpen || !rosterCrew || !CanCommand || now==null) return;
                        var unit=now.Units.Find(u=>u.Seat==now.Seat && u.Crew.Lineage==lineage);
                        int host=unit?.Id??now.Residents.Find(r=>r.Crew.Lineage==lineage).Host;
                        if (host<=0) return;
                        rosterLineage=lineage;
                        crewSelection=host;
                        SelectContact(host);
                        painted=Sheet.None;
                    },enabled:entries.Count>1 || focus!=(item.Host==0 ? item.Unit : item.Host),size:15,
                        binding:new HudTarget(lineage,shift,item.Host));
                }
                Step(328,"Previous",-1);
                Step(440,"Next",1);
                RosterLine(212,$"{info.Name(v.Own)}    ·    {index+1} of {entries.Count}",Mint,17,true);
                string post=current.Host==0 ? "Deployed" :
                    (current.Leaving ? "Leaving" : RidgeSelection.Find(v,current.Host)?.Kind==Hull.Ferry ?
                        "Aboard ferry" : "Sheltered at")+$" #{current.Host}";
                RosterLine(247,$"{RidgeTitle(current.Kind,v.Own)} #{current.Unit}    ·    {post}",White,16,true);
                int complement=CrewInfo.Complement(current.Kind);
                RosterLine(277,complement==1 ? $"Individual lead    ·    {current.Health}/{current.Maximum} HP" :
                    $"{info.Members}/{complement} staffed    ·    {info.Originals} original    ·    {info.Replacements} replacements to date",White);
                RosterLine(307,$"Rank {info.Rank}/{CrewInfo.TopRank}    ·    Highest rank {info.Honours}    ·    Service credits {info.Credits}",White);
                RosterLine(337,complement==1 ? "Service and honours belong to this individual." :
                    "New members train on duty. The crew keeps its name and honours.",Quiet,14,
                    compact:"New members train on duty. Crew name and honours stay.");
            }
            ui.Fill(new Rect(30,374,524,1),Hair);
            RosterLine(382,$"Honour roll    ·    Last {CrewInfo.RollLimit} lost crews",Amber,16,true);
            var roll=v.HonourRoll;
            if (roll.Length==0) RosterLine(418,"No crews lost.",Quiet);
            for (int i=0;i<roll.Length;i++)
            {
                var crew=roll[roll.Length-1-i];
                ui.Text(new Rect(30+i%2*264,416+i/2*36,260,32),
                    $"{crew.Name(v.Own)}   ·   Best {crew.Honours}   ·   {crew.Credits} credits",14,White);
            }
        }
    }
}
