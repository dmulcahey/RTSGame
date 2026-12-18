#nullable enable
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // The panel reads one seat's snapshot. Cargo, queued orders and paid
        // stock are different things. Nothing here advances a simulation clock.
        private struct RidgeTotals
        {
            public int Mobile, Workers, Idle, Army, Scouts, Queued;
            public int Count, Movers, Builders, Recon, AlloyLoad, RareLoad, Health, Maximum;
            public Contact? First, Producer, Lab, Blocked, Unstaffed;
        }

        private static bool HasBuilder(DuelView v,int pad)
        {
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.Kind==Hull.Worker && u.Pad==pad && u.State==Work.Build) return true;
            return false;
        }

        private RidgeTotals CountRidge(DuelView v)
        {
            RidgeTotals t=default;
            foreach (var u in v.Units)
            {
                if (u.Seat!=v.Seat) continue;
                if (RidgeStats.Mobile(u.Kind))
                {
                    t.Mobile++;
                    if (u.Kind==Hull.Worker)
                    {
                        t.Workers++;
                        if (u.State==Work.Idle) t.Idle++;
                    }
                    else if (u.Kind==Hull.Scout) t.Scouts++;
                    else t.Army++;
                }
                else
                {
                    t.Queued+=u.Queued;
                    if (u.Kind==Hull.Depot && u.BuildTicks==0 &&
                        (u.Id==v.ResearchSite || t.Lab==null ||
                         t.Lab.Id!=v.ResearchSite && u.Queued<t.Lab.Queued)) t.Lab=u;
                    if (u.Queued>0 && u.State==Work.Blocked) t.Blocked=u;
                    if (u.BuildTicks>0 && !HasBuilder(v,u.Pad)) t.Unstaffed=u;
                }
                if (!selected.Contains(u.Id)) continue;
                t.First??=u;
                t.Count++;
                if (RidgeStats.Mobile(u.Kind)) t.Movers++;
                if (u.Kind==Hull.Scout) t.Recon++;
                t.Health+=u.Health;
                t.Maximum+=u.Maximum;
                if (u.Kind==Hull.Worker)
                {
                    t.Builders++;
                    if (u.CargoKind==1) t.RareLoad+=u.Cargo;
                    else t.AlloyLoad+=u.Cargo;
                }
                if (u.Id!=v.ResearchSite && RidgeAdvance.CanTrain(v,u.Kind,Hull.Worker) && u.BuildTicks==0 &&
                    (t.Producer==null || u.Queued<t.Producer.Queued ||
                     u.Queued==t.Producer.Queued && u.Id<t.Producer.Id)) t.Producer=u;
            }
            return t;
        }

        private static string RidgeTitle(Hull kind,Side side) => kind switch
        {
            Hull.Base => "HQ", Hull.Lead => Machine(side), Hull.Patrol => "Guard",
            _ => kind.ToString()
        };

        private const string RidgeOpeningHint="Workers selected. Right-click an alloy deposit to start deliveries.";

        private void RidgePanel(DuelView v)
        {
            ObserveStudy(v);
            var t=CountRidge(v);
            if (message==RidgeOpeningHint && (t.Workers==0 || t.Workers!=t.Idle ||
                t.Count!=t.Workers || t.Builders!=t.Workers || placement.HasValue))
            {
                message="";
                until=0;
            }
            if (dragging) ui.Drag(Box(new Vector2(start.x,ui.H*Scale-start.y),Pointer));
            bool study=v.Config.Progression && t.Count==1 && t.First?.Kind==Hull.Depot &&
                t.First.BuildTicks==0 && !placement.HasValue;
            float projectWidth=v.Doctrine!=0 && v.Research==0 ? 1200 : 960;
            var projects=new Rect((ui.W-projectWidth)*.5f,ui.H-220,projectWidth,79);
            bool onScreen=RidgeMarkers(v,t.Builders>0,study ? projects : default);
            RidgeEconomyStrip(v,t);

            // FieldHud scales to at least 1440 x 810 points. Keep the action
            // group together on wide monitors, with the whole strip absorbing
            // clicks before registering its children (Hit searches in reverse).
            float x=(ui.W-1408)*.5f,y=ui.H-136;
            ui.Card(new Rect(x,y,1408,96));
            ui.Fill(new Rect(x+346,y+10,1,76),Hair);
            ui.Fill(new Rect(x+1002,y+10,1,76),Hair);
            RidgeSelectionInfo(v,t,onScreen,x+15,y);
            string? advice=RidgeActions(v,t,x+361,y+9);
            if (study) advice=RidgeProjects(v,t.First!,projects) ?? advice;
            advice=RidgeShortcuts(v,t,x+1016,y+8) ?? advice;
            StandingPanel(v,t);
            Utilities(v);
            DrawRoster(v);
            DrawCrossings(v);
            if(!campusOpen) TacticalPanel(v);
            DrawCampus(v);
            DrawPlans(v);
            if (!crossingsOpen) advice=DrawInset(v) ?? advice;
            if (t.Count==1 && t.First!=null && v.Config.Progression &&
                new Rect(x,y,346,96).Contains(Pointer/Scale))
            {
                var u=t.First;
                if (u.Kind==Hull.Worker)
                    advice=$"Rank {u.Veteran}/2   ·   +{u.Veteran*v.Config.VeteranPercent}% cargo   ·   {v.Config.VeteranWork} {(v.Config.VeteranWork==1 ? "delivery or repair" : "deliveries or repairs")} per rank.";
                else if (u.Kind==Hull.Patrol || u.Kind==Hull.Heavy || u.Kind==Hull.Lead)
                    advice=$"Rank {u.Veteran}/2   ·   +{u.Veteran*v.Config.VeteranPercent}% damage   ·   {v.Config.VeteranKills} {(v.Config.VeteranKills==1 ? "kill" : "kills")} per rank.";
            }
            var foot=new Rect(0,ui.H-34,ui.W,34);
            ui.Fill(foot,Panel);
            ui.Block(foot);
            bool notice=Time.unscaledTime<until && message.Length>0;
            string hint=PlacingBridge ? BridgeSiteHint : advice ?? (notice ? message : RidgeHint(v));
            ui.Text(new Rect(x,foot.y,918,34),hint,18,notice || advice!=null ? Amber : White);
            ui.Text(new Rect(x+920,foot.y,488,34),
                "WASD · Shift faster   ↑↓ tilt   Q/E orbit   Wheel zoom   H hide   Esc "+(placement.HasValue || PlacingBridge ? "cancel" : "menu"),
                14,Quiet,false,TextAnchor.MiddleRight);
        }

        private void RidgeEconomyStrip(DuelView v,RidgeTotals t)
        {
            // Keep the upper right clear for the platform's Metal display.
            ui.Card(new Rect(16,12,1000,55));
            ui.Fill(new Rect(16,12,4,55),Mint);
            ui.Text(new Rect(34,13,145,28),NameOf(v.Own),20,Mint,true);
            ui.Text(new Rect(34,39,145,23),"vs "+NameOf(v.Rival),16,Quiet);
            void Readout(float x,string title,string value,Color color)
            {
                ui.Fill(new Rect(x-12,22,1,35),Hair);
                ui.Text(new Rect(x,15,94,21),title,16,Quiet);
                ui.Text(new Rect(x,33,94,32),value,22,color,true);
            }
            Readout(193,"Alloy",v.AlloyFraction==0 ? v.Stock.ToString() : $"{v.Stock}.{v.AlloyFraction:00}",White);
            Readout(299,"Rare",v.RareFraction==0 ? v.Rare.ToString() : $"{v.Rare}.{v.RareFraction:00}",Amber);
            Readout(405,"Forces",$"{t.Mobile+v.Residents.Length} / {v.Config.Capacity}",White);
            var flagged=t.Blocked??t.Unstaffed;
            if (flagged!=null)
            {
                int id=flagged.Id;
                string issue=t.Blocked!=null ? "Exit blocked" : "Needs worker";
                ui.Button(new Rect(504,19,190,41),$"{t.Queued} queued\n"+RidgeTitle(flagged.Kind,v.Own)+" · "+issue,
                    ()=>SelectContact(id),active:true,size:15);
            }
            else Readout(515,"Queued",t.Queued.ToString(),White);
            ui.Button(new Rect(702,19,176,41),$"Idle workers   {t.Idle}    I",SelectIdle,enabled:t.Idle>0,active:t.Idle>0,size:17);
            ui.Button(new Rect(886,19,121,41),planning?"Plan · P":v.Paused?"Paused · F2":"Admin   F2",ShowAdmin,enabled:!planning,primary:v.Paused,size:17);
        }

        // Paid orders retain their own duration and fee across live edits.
        // The buttons below use the cost of the next order instead.
        private static int RidgeProgress(Contact u)
        {
            int total=u.BuildTicks>0 ? u.BuildTotal : u.QueueTotal;
            int left=u.BuildTicks>0 ? u.BuildTicks : u.QueueTicks;
            return total>0 ? Mathf.Clamp((int)(100L*(total-left)/total),0,100) : 0;
        }

        private static string RidgeFee(Contact u) => u.PaidRare>0
            ? $"{u.PaidAlloy} alloy and {u.PaidRare} rare" : $"{u.PaidAlloy} alloy";

        private static string RidgeStatus(DuelView v,Contact u)
        {
            if (v.Research>0 && u.Id==v.ResearchSite)
                return RidgeAdvance.Name(v.Own,v.Research)+"   ·   "+StudyPercent(v)+"%";
            if (u.Kind==Hull.Scout)
                return (u.Jamming?"Jamming":u.Concealed?"In cover":u.State==Work.Move?"Exposed · moving":"Exposed · listening")+$"   ·   {RidgeAdvance.Sight(v,u.Kind)/1000f:0.#} m sight";
            if (u.BuildTicks>0)
                return $"Building {RidgeProgress(u)}%   ·   "+
                    (HasBuilder(v,u.Pad) ? "Worker assigned" : "Needs worker");
            if (u.Queued>0)
            {
                string next=RidgeTitle(u.Next,v.Own);
                return u.State==Work.Blocked ? $"{next} ready   ·   Clear exit" :
                    $"{next}   ·   {RidgeProgress(u)}%   ·   {u.Queued} queued";
            }
            if (u.Kind==Hull.Worker)
            {
                string job=u.State switch
                {
                    Work.Gather => u.WorkTicks>0 ? "Loading" : "To deposit", Work.Return => "Returning", Work.Move => "Moving",
                    Work.Breach => "Attacking a crossing",
                    Work.Engineer => u.WorkTicks>0 ? "Engineering a crossing" : "To the landing",
                    Work.Board => "Boarding #"+u.BoardingId,
                    Work.Salvage => (u.Capturing?"Rebuilding #":"Stripping #")+u.WreckId,
                    Work.Commission =>"Terrace works    ·    V",
                    Work.Resupply => u.AmmoPack>0?"Deliver to #"+u.ResupplyId:"Loading for #"+u.ResupplyId,
                    Work.Repair => (u.WorkTicks>0 ? "Repairing #" : "To repair #")+u.RepairId,
                    Work.Build => "Building", Work.Blocked => "Blocked", _ => "Idle"
                };
                if (u.AmmoPack>0) return $"{job}   ·   {u.AmmoPack} "+(u.AmmoPack==1?"round":"rounds");
                return $"{job}   ·   "+(u.Cargo==0 ? "Empty" : $"Carrying {u.Cargo} "+(u.CargoKind==1 ? "rare" : "alloy"));
            }
            if(u.Kind==Hull.Heavy && u.Rounds==0) return "Empty   ·   Worker + T to supply";
            if(u.AimSite>=0) return "Clearing site #"+(u.AimSite+1);
            if (u.FiringAt>0) return "Firing";
            if (u.State==Work.Attack || u.AttackId>0) return "Attacking";
            if (u.Kind==Hull.Base || u.Kind==Hull.Depot) return "Queue empty";
            if (u.State==Work.Move) return "Moving";
            return u.State==Work.Blocked ? "Blocked" : "Standing by";
        }

        private void RidgeSelectionInfo(DuelView v,RidgeTotals t,bool onScreen,float x,float y)
        {
            if (t.First==null)
            {
                ui.Text(new Rect(x,y+8,315,35),"Select a unit or building",21,White,true);
                ui.Text(new Rect(x,y+43,315,43),"Drag to select a group.\nShift-click to add or remove.",17,Quiet);
                return;
            }
            string title=t.Count==1 ? RidgeTitle(t.First.Kind,v.Own)+"  #"+t.First.Id : $"{t.Count} selected";
            if (t.Count==1 && t.First.Veteran>0 && v.Config.Progression)
                title+="   ·   Rank "+t.First.Veteran;
            ui.Text(new Rect(x,y+5,210,29),title,title.Length>15 ? 17 : 21,Mint,true);
            if (!onScreen) ui.Text(new Rect(x+210,y+5,106,29),"Offscreen",16,Amber,true,TextAnchor.MiddleRight);
            float ratio=t.Maximum>0 ? Mathf.Clamp01(t.Health/(float)t.Maximum) : 0;
            ui.Fill(new Rect(x,y+44,142,7),Hair);
            ui.Fill(new Rect(x,y+44,142*ratio,7),ratio<.3f ? Coral : White);
            ui.Text(new Rect(x+151,y+34,166,27),$"{t.Health} / {t.Maximum} HP",17,White);
            string detail=t.Count==1 ? RidgeStatus(v,t.First) : t.Builders>0 ?
                $"{t.Builders} {(t.Builders==1 ? "worker" : "workers")}   ·   {t.AlloyLoad} alloy   {t.RareLoad} rare" :
                t.Count==t.Recon ? "Scouting group" : t.Count==t.Movers && t.Recon==0 ? "Combat group" :
                t.Movers==0 ? "Buildings" : "Mixed group";
            ui.Text(new Rect(x,y+60,320,29),detail,17,Quiet);
            if (t.Count==1 && (t.First.BuildTicks>0 || t.First.Queued>0))
            {
                ui.Fill(new Rect(x,y+88,315,3),Hair);
                ui.Fill(new Rect(x,y+88,3.15f*RidgeProgress(t.First),3),t.First.State==Work.Blocked ? Amber : Mint);
            }
        }

        private static int StudyPercent(DuelView v) => v.ResearchTotal>0
            ? Mathf.Clamp((int)(100L*(v.ResearchTotal-v.ResearchTicks)/v.ResearchTotal),0,100) : 0;

        private string? RidgeShortcuts(DuelView v,RidgeTotals t,float x,float y)
        {
            string baseLabel=RidgeBuilding(v,v.HomePad)?.BuildTicks==0 ? "HQ" : t.Lab!=null ? "Depot" : "Tower";
            Rect Key(int col,int row) => new Rect(x+col*96,y+row*43,91,37);
            ui.Button(Key(0,0),baseLabel+"   B",SelectHQ,size:15);
            ui.Button(Key(1,0),$"Workers {t.Workers}",SelectWorkers,enabled:t.Workers>0,size:14);
            ui.Button(Key(2,0),$"Army {t.Army}  F",SelectArmy,enabled:t.Army>0,size:14);
            ui.Button(Key(3,0),$"Scouts {t.Scouts}  G",SelectScouts,enabled:t.Scouts>0,size:14);
            ui.Button(Key(0,1),"All units",()=>SelectAll(v),enabled:t.Mobile>0,size:15);
            ui.Button(Key(1,1),"Overview",()=>ridge!.SetMode(0),size:15);
            ui.Button(Key(2,1),"Follow",()=>FocusSelection(v),enabled:t.Count>0,size:15);
            int id=t.Lab?.Id ?? -1;
            string status=v.Research>0 ? $"Tech {StudyPercent(v)}%" :
                v.NetworkBuilt && !v.NetworkActive ? "Link down" : "Tech";
            ui.Button(Key(3,1),status,()=>SelectContact(id),enabled:id>0 && v.Config.Progression,
                active:v.Research>0,size:14);
            var p=Pointer/Scale;
            if (Key(2,1).Contains(p)) return "Space follows the selection.";
            if (Key(3,0).Contains(p)) return "Scouts are fast and unarmed. Send them to reveal enemy positions.";
            if (!Key(3,1).Contains(p)) return null;
            if (!v.Config.Progression) return "Progression is off in these match rules.";
            if (v.Research>0) return RidgeAdvance.Name(v.Own,v.Research)+$"   ·   Depot #{id}   ·   {StudyPercent(v)}%";
            if (v.NetworkBuilt && !v.NetworkActive) return "Restore the network with two completed depots.";
            if (v.Doctrine!=0) return "Tech at a free depot. Siege, a changeable fit and the two-depot network are separate studies.";
            return id>0 ? $"Select Depot #{id} for research. Its training queue must be empty." :
                "Build a depot to research a doctrine and unlock Siege.";
        }

        private string? RidgeProjects(DuelView v,Contact site,Rect box)
        {
            ui.Card(box);
            float x=box.x+14,y=box.y+6;
            var c=v.Config;
            string Fee(int project) => $"{c.ProjectAlloy(project)} alloy + {c.ProjectRare(project)} rare";
            if (v.Research>0)
            {
                int project=v.Research;
                int pct=StudyPercent(v);
                int id=v.ResearchSite;
                bool here=id==site.Id;
                var lab=RidgeSelection.Find(v,id);
                bool partner=project==RidgeAdvance.Network && !v.NetworkReady;
                string state=partner ? "Held until a second depot is complete" :
                    lab!=null && lab.GridHeld!=0 ? "Held for "+UtilityHold(lab.GridHeld) : $"Training paused at Depot #{id}";
                string paid=$"{v.StudyPaidAlloy} alloy + {v.StudyPaidRare} rare";
                ui.Text(new Rect(x,y,630,26),RidgeAdvance.Name(v.Own,project)+
                    $"   ·   {pct}%   ·   "+state,17,partner || lab!=null && lab.GridHeld!=0 ? Amber : Mint,true);
                ui.Text(new Rect(x,y+27,636,24),$"Paid {paid}   ·   Losing Depot #{id} forfeits payment.",16,White);
                ui.Fill(new Rect(x,y+58,600,5),Hair);
                ui.Fill(new Rect(x,y+58,6*pct,5),Mint);
                ui.Button(new Rect(x+646,y+5,284,54),here ? "Cancel research\nRefund "+paid : $"Select research depot #{id}",
                    ()=>{
                        var current=view;
                        if (current==null || current.Research!=project || current.ResearchSite!=id) return;
                        if (here) CancelStudy(id); else SelectContact(id);
                    },size:15);
                return null;
            }
            bool choosing=v.Doctrine==0;
            int first=choosing ? 1 : 3;
            int last=choosing ? 2 : RidgeAdvance.LastProject;
            float left=choosing ? 416 : 252;
            float stride=choosing ? 260 : (box.width-28-left)/(last-first+1);
            string heading=choosing ? "Choose one doctrine for this match" : RidgeAdvance.Name(v.Own,v.Doctrine);
            string delivered=choosing ? $"Delivered   {v.Delivered}/{c.RequiredAlloy(first)} alloy   ·   {v.DeliveredRare}/{c.RequiredRare(first)} rare" :
                $"Delivered   {v.Delivered} A   ·   {v.DeliveredRare} R";
            string need=choosing ? RidgeAdvance.Need(v,site,first) : site.Queued>0 ? "Finish recruitment" : "";
            string detail=choosing ? "The depot pauses training while researching." :
                v.Fit==0 ? "One shared fit at a time" : "Fit   ·   "+RidgeAdvance.Name(v.Own,v.Fit);
            string? hover=null;
            for (int k=0;k<=last-first;k++)
            {
                int project=first+k;
                var button=new Rect(x+left+k*stride,y+1,stride-6,65);
                bool allowed=RidgeAdvance.CanStudy(v,site,project);
                bool fit=project==RidgeAdvance.Optics || project==RidgeAdvance.Tools;
                bool network=project==RidgeAdvance.Network;
                bool earned=project==3 && v.Siege || fit && v.Fit==project || network && v.NetworkBuilt;
                string benefit=RidgeAdvance.Benefit(v.Own,project);
                string terms=!earned ? Fee(project) : network ? v.NetworkActive ? "Linked" : "Offline · need two depots" :
                    fit ? "Fitted" : "Complete";
                string caption=RidgeAdvance.Name(v.Own,project)+"\n"+benefit+"\n"+terms;
                ui.Button(button,caption,()=>Study(site.Id,project),enabled:allowed,active:earned,size:choosing ? 15 : 14);
                if (!button.Contains(Pointer/Scale)) continue;
                if (earned)
                {
                    hover=network && !v.NetworkActive ? "Restore two completed depots to reactivate this network without paying again." :
                        fit ? "This fit is shared. Research the other fit to switch. Each change costs the listed fee." : benefit;
                    continue;
                }
                delivered=$"Delivered   {v.Delivered}/{c.RequiredAlloy(project)} A   ·   {v.DeliveredRare}/{c.RequiredRare(project)} R";
                string reason=RidgeAdvance.Need(v,site,project);
                string effect=network ? "Needs two complete depots" :
                    fit && v.Fit!=0 ? "Replaces "+RidgeAdvance.Name(v.Own,v.Fit)+" on completion" :
                    fit ? "One shared fit at a time" : "Full refund if cancelled";
                hover=$"{(allowed ? effect : reason)}   ·   {Fee(project)}   ·   {c.ProjectTicks(project)/(float)Duel.Rate:0.#} s";
                if (allowed) detail=effect;
                need=reason;
            }
            ui.Text(new Rect(x,y,left-6,23),heading,17,Mint,true);
            ui.Text(new Rect(x,y+23,left-6,22),delivered,15,White);
            ui.Text(new Rect(x,y+45,left-6,22),need.Length>0 ? need : detail,15,need.Length>0 ? Amber : Quiet);
            return hover;
        }

        private static Contact? RidgeBuilding(DuelView v,int pad)
        {
            foreach (var u in v.Units)
                if (u.Seat==v.Seat && u.Pad==pad && !RidgeStats.Mobile(u.Kind)) return u;
            return null;
        }

        private string? RidgeActions(DuelView v,RidgeTotals t,float x,float y)
        {
            bool studying=v.Research>0 && t.Count==1 && t.First?.Id==v.ResearchSite;
            bool train=(t.Producer!=null || studying) && !placement.HasValue;
            bool building=t.Builders>0 && !train;
            string? advice=null;
            string title;
            if (placement.HasValue)
                title="Place "+RidgeTitle(placement.Value,v.Own)+" on its marked pad. Esc cancels.";
            else if (studying) title="Research in progress. Train at another depot or HQ.";
            else if (train && t.Producer!=null)
                title=t.Producer.DeployTicks>0 ? $"Deploying {RidgeOrders.Name(t.Producer.Next)}  ·  {t.Producer.DeployTicks/(float)Duel.Rate:0.0}s left.  Orders   J" :
                    t.Producer.State==Work.Blocked ? "Clear the exits. Paid "+RidgeFee(t.Producer)+"." :
                    t.Producer.Queued>=v.Config.QueueLimit ? "Training queue full." :
                    RidgeEconomy.CanRetrain(v) ? "Convert one unit to restore your workforce." :
                    t.Mobile+v.Residents.Length+t.Queued>=v.Config.Capacity ? "Unit limit reached, including queued units." :
                    t.Movers>0 ? "Train   /   Right-click ground to move selected units." :
                    t.Count>1 ? "Train at "+RidgeTitle(t.Producer.Kind,v.Own)+"   /   Shortest queue first." :
                    t.Producer.Queued>0 ? "Train   /   First job paid "+RidgeFee(t.Producer)+"." :
                    "Train   /   Right-click ground to set a rally point.";
            else if (building && t.Count==1 && t.First!=null && t.First.State==Work.Build &&
                (t.First.PaidAlloy>0 || t.First.PaidRare>0))
                title="Build   /   Reserved "+RidgeFee(t.First)+".";
            else if (building) title="Build   /   Right-click to gather or repair an ally.";
            else if (t.First!=null && t.First.BuildTicks>0) title="Construction   /   Paid "+RidgeFee(t.First)+".";
            else if (t.Count>0 && t.Count==t.Recon) title="Scouts are unarmed. Right-click ground to explore.";
            else if (t.Count>0) title="Right-click a visible enemy to attack.";
            else title="Destroy every completed enemy building.";
            ui.Text(new Rect(x,y,482,27),title,17,White,true);
            if (train || building)
            {
                for (int i=0;i<(train ? 4 : 3);i++)
                {
                    Hull kind=train ? (i==0 ? Hull.Worker : i==1 ? Hull.Patrol : i==2 ? Hull.Scout : Hull.Heavy) :
                        (i==0 ? Hull.Depot : i==1 ? Hull.Tower : Hull.Base);
                    string label=RidgeTitle(kind,v.Own);
                    bool enabled=train ? CanTrainSelection(v,kind) : CanBuildSelection(v,kind);
                    int price=v.Config.Price(kind),rare=v.Config.RareCost(kind);
                    string cost=rare>0 ? $"{price} A + {rare} R" : $"{price} alloy";
                    int donor=train && kind==Hull.Worker ? RidgeEconomy.RetrainId(v) : -1;
                    var fighter=RidgeSelection.Find(v,donor);
                    if (fighter!=null) cost=$"Use {RidgeOrders.Name(fighter.Kind)} #{donor}";
                    bool techOnly=train && kind==Hull.Heavy && v.Config.Progression && !v.Siege;
                    bool yardOnly=train && kind==Hull.Heavy && v.Config.HeavyYard &&
                        !System.Array.Exists(v.Units,u=>u.Seat==v.Seat && u.Kind==Hull.Depot &&
                            u.Id!=v.ResearchSite && u.BuildTicks==0 && selected.Contains(u.Id));
                    if (studying) cost="Researching";
                    else if (techOnly) cost="Needs Siege";
                    else if (yardOnly) cost="Needs depot";
                    if (building)
                    {
                        int pad=RidgeOrders.PadFor(v,kind);
                        var site=RidgeBuilding(v,pad);
                        if (HasBuilder(v,pad)) cost="In progress";
                        else if (site!=null) cost=site.BuildTicks==0 ? "Built" : "Resume free";
                    }
                    float stride=train ? 120 : 161;
                    var button=new Rect(x+i*stride,y+29,stride-6,49);
                    if (button.Contains(Pointer/Scale))
                    {
                        if (studying) advice=title;
                        else if (techOnly) advice="Select Tech. Complete one doctrine at a depot, then research Siege.";
                        else if (yardOnly) advice="Select a completed depot that is free to train a heavy.";
                        else if (fighter!=null)
                            advice=$"This consumes {RidgeOrders.Name(fighter.Kind)} #{donor} to train a worker.";
                        else if (!enabled && building)
                            advice=RidgeOrders.Build(v,selected,RidgeOrders.PadFor(v,kind),kind).Hint;
                        else if (!enabled && (v.Stock<price || v.Rare<rare))
                        {
                            int alloyDue=Mathf.Max(0,price-v.Stock),rareDue=Mathf.Max(0,rare-v.Rare);
                            advice=alloyDue==0 ? $"Need {rareDue} more rare ore." :
                                rareDue==0 ? $"Need {alloyDue} more alloy." :
                                $"Need {alloyDue} more alloy and {rareDue} more rare ore.";
                        }
                        else if (!enabled) advice=title;
                        else if (kind==Hull.Scout) advice=$"Unarmed   ·   {RidgeAdvance.Sight(v,kind)/1000f:0.#} m sight   ·   Send scouts to find enemy positions.";
                        else if (rare>0 && !building) advice=$"Train {label} for {price} alloy and {rare} rare.";
                    }
                    ui.Button(button,label+"\n"+cost,
                        ()=>{
                            var now=view;
                            if (now==null || now.ConfigRevision!=v.ConfigRevision) return;
                            if (train && kind==Hull.Worker)
                            {
                                // A displayed alloy purchase may never silently
                                // sacrifice a combat unit after a snapshot change.
                                if (RidgeEconomy.RetrainId(now)!=donor)
                                { Notice("Worker cost changed. Check the new order."); return; }
                            }
                            if (train) Train(kind); else StartBuild(kind);
                        },
                        enabled:enabled && !studying,active:placement==kind,size:train && cost.Length>12 ? 13 : 15);
                }
            }
            else
            {
                string instruction=t.Count==0 ? "Select workers to gather alloy. Select HQ to train." :
                    t.First!=null && t.First.BuildTicks>0 ? (HasBuilder(v,t.First.Pad) ?
                        "Foundations do not count toward victory." : "Select a worker and right-click here to resume.") :
                    t.First?.Kind==Hull.Tower ? "Towers fire automatically within range." :
                    "Right-click to move. Ctrl/Cmd + 1–9 saves a group.";
                ui.Text(new Rect(x,y+30,485,45),instruction,17,Quiet);
            }
            if (placement.HasValue)
                ui.Button(new Rect(x+491,y,134,36),"Cancel   Esc",CancelBuild,primary:true);
            else
            {
                var stop=new Rect(x+491,y,134,36);
                if (train && stop.Contains(Pointer/Scale))
                    advice="Stop clears rally and targeting orders. Paid training continues.";
                ui.Button(stop,"Stop",StopSelection,enabled:CanStopSelection(v));
            }
            ui.Button(new Rect(x+491,y+42,134,36),"Surrender…",ConfirmConcede);
            return advice;
        }

        // Tags are world targets, not button panels. The same rendered
        // rectangles are used by the controls owner's hover and click resolver.
        private readonly List<(Rect Box,int Id)> ridgeNodes=new List<(Rect,int)>(RidgeLayout.SiteCount);
        private readonly List<(Rect Box,int Id)> ridgePads=new List<(Rect,int)>(RidgeLayout.PadCount);
        private readonly List<(Rect Box,int Id)> ridgeContacts=new List<(Rect,int)>(12);
        private readonly List<Rect> ridgePins=new List<Rect>(352);
        private readonly List<Bounds> ridgeShelters=new List<Bounds>(RidgeLayout.PadCount);
        private readonly List<(int Id,Vector2 Point,bool Pad,bool Compact)> ridgeSites=
            new List<(int,Vector2,bool,bool)>(RidgeLayout.SiteCount+RidgeLayout.PadCount);

        private int RidgeNodeLabel(Vector2 pixel) => RidgeTagAt(ridgeNodes,pixel);
        private int RidgePadLabel(Vector2 pixel) => RidgeTagAt(ridgePads,pixel);
        private int RidgeContactLabel(Vector2 pixel) => RidgeTagAt(ridgeContacts,pixel);

        private int RidgeTagAt(List<(Rect Box,int Id)> labels,Vector2 pixel)
        {
            if (clean || !CanCommand || Scale<=0) return -1;
            var point=new Vector2(pixel.x/Scale,ui.H-pixel.y/Scale);
            var current=view;
            if (current==null) return -1;
            foreach (var label in labels)
            {
                if (!label.Box.Contains(point)) continue;
                if (labels==ridgeNodes && !RidgeSelection.KnownNode(current,label.Id)) return -1;
                if (labels==ridgePads && !RidgeLayout.Allowed(current.Seat,current.HomePad,label.Id)) return -1;
                if (labels==ridgeContacts && RidgeSelection.Find(current,label.Id)==null) return -1;
                return label.Id;
            }
            return -1;
        }

        // FieldHud.Place can stack a tag several rows away from its owner.
        // Keep map targets local even in a formation. If all eight positions
        // are taken, leave the actual machine or ground marker clickable.
        private bool RidgeSpace(Rect box)
        {
            if (box.yMax>ui.H-142 || box.y<74 || box.x<5 || box.xMax>ui.W-5) return false;
            foreach (var pin in ridgePins) if (pin.Overlaps(box)) return false;
            return true;
        }

        private void RidgeTag(List<(Rect Box,int Id)> labels,int id,Vector2 anchor,float gap,
            string caption,float width,Color color,bool compact,bool chosen=false,float flank=0)
        {
            float h=compact ? 20 : 25;
            float sign=flank==0 ? (anchor.x<ui.W*.5f ? -1 : 1) : flank;
            for (int attempt=0;attempt<8;attempt++)
            {
                int slot=flank!=0 && attempt<4 ? (attempt+2)%4 : attempt;
                float dx=slot<2 ? 0 : (slot%2==0 ? sign : -sign);
                float dy=slot==0 || slot==4 || slot==5 ? -1 : slot==2 || slot==3 ? 0 : 1;
                var box=new Rect(anchor.x+dx*(gap+width*.5f)-width*.5f,
                    anchor.y+dy*(gap+h*.5f)-h*.5f,width,h);
                if (!RidgeSpace(box)) continue;
                ridgePins.Add(new Rect(box.x-2,box.y-2,box.width+4,box.height+4));
                Vector2 near=new Vector2(Mathf.Clamp(anchor.x,box.x,box.xMax),Mathf.Clamp(anchor.y,box.y,box.yMax));
                // Use only a short pointer next to the caption, leaving the
                // model clear and avoiding lines through nearby unit badges.
                Vector2 toward=(anchor-near).normalized;
                for (int n=3;n<gap && n<=10;n+=4) ui.Fill(Center(near+n*toward,2),color);
                ui.Fill(box,chosen ? color : Panel);
                ui.Fill(new Rect(box.x,box.y,3,box.height),color);
                ui.Text(box,caption,compact ? 13 : 15,chosen ? Ink : color,true,TextAnchor.MiddleCenter);
                labels.Add((box,id));
                break;
            }
        }

        private static bool RidgeCompact(Camera lens,Vector3 world,float focal) =>
            Vector3.Dot(lens.transform.forward,world-lens.transform.position)>focal/15;

        private void RidgeGroundMarks(DuelView v,bool builders,float focal)
        {
            var scene=ridge!;
            ridgeSites.Clear();
            for (int i=0;i<v.Layout.SiteTotal;i++)
            {
                if (!RidgeSelection.KnownNode(v,i)) continue;
                var node=v.Layout.Site(i);
                var world=scene.Ground(node.X,node.Y)+Vector3.up*RidgeIndustry.SiteHeight;
                if (!ui.Project(scene.Lens,world,out var p)) continue;
                int left=v.Remaining[i];
                Color tint=left==0 ? Quiet : RidgeLayout.IsRare(node.Type) ? Amber : White;
                ui.Fill(Center(p,10),Ink);
                ui.Edge(Center(p,8),tint,2);
                ridgePins.Add(Center(p,14));
                ridgeSites.Add((i,p,false,RidgeCompact(scene.Lens,world,focal)));
            }
            if (!builders) return;
            for (int i=0;i<RidgeLayout.PadCount;i++)
            {
                if (!RidgeLayout.Allowed(v.Seat,v.HomePad,i)) continue;
                Hull kind=RidgeLayout.Structure(i);
                if (placement.HasValue && placement.Value!=kind || RidgeBuilding(v,i)!=null) continue;
                var pad=v.Layout.Pad(i);
                var world=scene.Ground(pad.X,pad.Y)+Vector3.up*(RidgeIndustry.PadHeight*.5f);
                if (!ui.Project(scene.Lens,world,out var p)) continue;
                bool ready=RidgeOrders.Build(v,selected,i,kind).Allowed;
                Color tint=ready ? Mint : Quiet;
                ui.Edge(Center(p,19),Ink,4);
                ui.Edge(Center(p,17),tint,2);
                ridgePins.Add(Center(p,23));
                ridgeSites.Add((i,p,true,RidgeCompact(scene.Lens,world,focal)));
            }
        }

        private void RidgeSiteTags(DuelView v)
        {
            foreach (var (i,p,pad,compact) in ridgeSites)
            {
                if (pad)
                {
                    Hull kind=RidgeLayout.Structure(i);
                    bool ready=RidgeOrders.Build(v,selected,i,kind).Allowed;
                    string suffix=HasBuilder(v,i) ? " · assigned" : " pad";
                    string label=RidgeTitle(kind,v.Own)+suffix;
                    RidgeTag(ridgePads,i,p,15,label,14+label.Length*(compact?7:8),
                        ready ? Mint : Quiet,compact,ready && placement==kind);
                    continue;
                }
                int left=v.Remaining[i];
                bool rare=RidgeLayout.IsRare(v.Layout.Site(i).Type);
                string name=rare ? "Rare" : "Alloy";
                string amount=v.Observed(i) ? left.ToString() : "?";
                string text=left==0 ? "Depleted" : (compact ? (rare ? "R" : "A") : name)+" "+amount;
                Color tint=left==0 ? Quiet : rare ? Amber : White;
                RidgeTag(ridgeNodes,i,p,compact ? 10 : 15,text,
                    15+text.Length*(compact?8:9),tint,compact);
            }
        }

        // Two leads may pass in one screen pixel at survey distance. Their
        // slots are per seat and repopulated only from currently seen actors.
        private readonly (Rect Body,float Radius,Contact? Unit)[] ridgeLeads=
            new (Rect,float,Contact?)[2];

        private bool RidgeMarkers(DuelView v,bool builders,Rect projects)
        {
            var scene=ridge!;
            var lens=scene.Lens;
            float scale=Scale;
            float focal=RidgeSelection.FocalPixels(lens)/scale;
            bool visible=false;
            ridgeNodes.Clear();
            ridgePads.Clear();
            ridgeContacts.Clear();
            ridgePins.Clear();
            if (!crossingsOpen) ridgePins.Add(InsetFrame(v.Layout));
            ridgeShelters.Clear();
            // Only seat-visible, completed structures can mask a crew. The
            // render kits have no physics colliders. Use their service bounds.
            foreach (var site in v.Units)
            {
                if (site.BuildTicks>0 || RidgeStats.Mobile(site.Kind)) continue;
                float wide=RidgeField.Radius(v,site),high=RidgeField.Height(v,site);
                float deep=site.Kind==Hull.Tower ? wide : RidgeLayout.PadHalfZ*.001f;
                var centre=scene.Member(site)+Vector3.up*(RidgeIndustry.PadHeight+high);
                ridgeShelters.Add(new Bounds(centre,new Vector3(wide,high,deep)*2));
            }
            if (projects.width>0) ridgePins.Add(projects);
            RidgeGroundMarks(v,builders,focal);
            ridgeLeads[0]=ridgeLeads[1]=default;
            healthBars.Clear();
            for (int i=0;i<v.Units.Length;i++)
            {
                var u=v.Units[i];
                bool mobile=RidgeStats.Mobile(u.Kind);
                bool own=u.Seat==v.Seat;
                bool chosen=own && selected.Contains(u.Id);
                if (chosen) RidgeDestination(v,u,mobile);
                var pixel=RidgeSelection.Pixel(scene,v,i);
                if (pixel.z<lens.nearClipPlane || pixel.z>lens.farClipPlane || !lens.pixelRect.Contains(pixel)) continue;
                var p=new Vector2(pixel.x/scale,ui.H-pixel.y/scale);
                float radius=RidgeSelection.Radius(v,i,focal/pixel.z);
                bool lead=u.Kind==Hull.Lead;
                float r=Mathf.Max(lead ? 6 : 3,radius+Mathf.Min(4,radius*.34f));
                if (chosen && p.y>=74 && p.y<ui.H-142) visible=true;
                if (lead)
                {
                    var body=Center(p,2*(r+6));
                    ridgeLeads[u.Seat]=(body,radius,u);
                    ridgePins.Add(body);
                }
                else
                {
                    ridgePins.Add(Center(p,Mathf.Clamp(2*r,8,80)));
                    RidgeBody(u,p,r,radius,chosen,own ? Mint : Copper);
                }
                if (u.Maximum>0 && (chosen || u.Health<u.Maximum)) RidgeHealth(u,p,r,lead || !mobile);
            }

            // An HP meter is never the ownership indicator. Damage and maximum
            // come from the current contact, including changes to custom rules.
            for (int i=0;i<ridgeLeads.Length;i++)
            {
                var (body,radius,u)=ridgeLeads[i];
                if (u==null) continue;
                bool own=u.Seat==v.Seat;
                var side=own ? v.Own : v.Rival;
                Color tint=own ? Mint : Copper;
                bool chosen=own && selected.Contains(u.Id);
                var other=ridgeLeads[1-i];
                float sign=side==Side.FarShore ? -1 : 1;
                float dx=body.center.x-other.Body.center.x;
                if (other.Unit!=null && Mathf.Abs(dx)>2) sign=Mathf.Sign(dx);
                bool split=other.Unit!=null && radius<28 && other.Radius<28 && body.Overlaps(other.Body);
                if (split)
                {
                    var half=body;
                    half.width=body.width*.5f-2;
                    if (sign>0) half.x=body.center.x+2;
                    GUI.BeginGroup(ui.Actual(half));
                    RidgeBody(u,body.center-half.position,body.width*.5f-6,radius,chosen,tint);
                    GUI.EndGroup();
                }
                else RidgeBody(u,body.center,body.width*.5f-6,radius,chosen,tint);
                bool compact=radius<12;
                RidgeTag(ridgeContacts,u.Id,body.center,body.width*.5f+5,
                    "Lead · "+Machine(side),compact ? 90 : 107,tint,compact,chosen,sign);
            }
            foreach (var u in v.Units)
            {
                if (RidgeStats.Mobile(u.Kind)) continue;
                var world=scene.Member(u)+Vector3.up*RidgeField.Height(v,u);
                if (!ui.Project(lens,world,out var point)) continue;
                bool compact=RidgeCompact(lens,world,focal);
                bool own=u.Seat==v.Seat;
                string name=RidgeTitle(u.Kind,own ? v.Own : v.Rival);
                // The physical state is public on visible depots. Progress,
                // payment and production stay with the owner.
                if (u.FieldStage>0) name+=u.FieldStage switch
                {
                    1=>" · Linking", 2=>" · Link held", 3=>" · Linked", 4=>" · Offline", _=>""
                };
                if (own && u.BuildTicks>0) name+=HasBuilder(v,u.Pad) ? $" {RidgeProgress(u)}%" : " · paused";
                else if (own && u.Id==v.ResearchSite && v.Research!=0) name+=$" · Tech {StudyPercent(v)}%";
                else if (own && u.State==Work.Blocked) name+=" · blocked";
                else if (own && u.Queued>0) name+=compact ? $" +{u.Queued}" : $" · {u.Queued} queued";
                float radius=RidgeField.Radius(v,u)*focal/lens.WorldToScreenPoint(world).z;
                float gap=Mathf.Clamp(radius+8,15,45);
                RidgeTag(ridgeContacts,u.Id,point,gap,name,17+name.Length*(compact ? 8 : 9),
                    own ? Mint : Copper,compact,own && selected.Contains(u.Id));
            }
            foreach(var w in v.Wrecks)
            {
                if(!w.Reusable && w.Amount<=0) continue;
                bool chosen=utilitiesOpen && (wreckId==w.Id || wreckId==0 && v.Wrecks[0].Id==w.Id);
                var point=scene.Ground(w.X,w.Y)+Vector3.up*.28f;
                if(!ui.Project(lens,point,out var p)) continue;
                if(chosen || builders)
                {
                    ui.Edge(Center(p,chosen?18:10),Amber,chosen?2:1);
                    if(chosen)
                    {
                        var idBox=new Rect(p.x-40,p.y-39,80,23);
                        if(RidgeSpace(idBox))
                        {
                            ridgePins.Add(idBox);
                            ui.Fill(idBox,Ink);
                            ui.Text(idBox,(w.Reusable?"Hull #":"Scrap #")+w.Id,13,Amber,true,TextAnchor.MiddleCenter);
                        }
                    }
                }
            }
            RidgeSiteTags(v);
            return visible;
        }

        private void RidgeDestination(DuelView v,Contact u,bool mobile)
        {
            var scene=ridge!;
            if (mobile)
            {
                if ((u.X!=u.TargetX || u.Y!=u.TargetY) &&
                    ui.Project(scene.Lens,scene.Ground(u.TargetX,u.TargetY),out var goal))
                    ui.Edge(Center(goal,selected.Count==1 ? 13 : 7),Amber,1.5f);
                return;
            }
            if (u.Kind!=Hull.Base && u.Kind!=Hull.Depot) return;
            if (u.State==Work.Blocked)
                for (int i=0;i<RidgeLayout.SlotCount;i++)
                {
                    var exit=v.Layout.ExitAt(u.Pad,i);
                    if (ui.Project(scene.Lens,scene.Ground(exit.X,exit.Y),out var mark))
                        ui.Edge(Center(mark,17),Coral,2);
                }
            if ((u.RallyX!=0 || u.RallyY!=0) &&
                ui.Project(scene.Lens,scene.Ground(u.RallyX,u.RallyY),out var rally))
            {
                ui.Fill(new Rect(rally.x,rally.y-20,2,20),Amber);
                ui.Fill(new Rect(rally.x+2,rally.y-20,13,8),Amber);
            }
        }

        private void RidgeHealth(Contact u,Vector2 p,float radius,bool landmark)
        {
            float width=landmark ? 48 : Mathf.Clamp(2*radius,17,31);
            var bar=new Rect(p.x-width*.5f,p.y-radius-12,width,4);
            foreach (var old in healthBars)
                if (bar.Overlaps(old)) bar.y=old.y-7;
            if (bar.y<74 || bar.yMax>ui.H-142) return;
            healthBars.Add(bar);
            ridgePins.Add(bar);
            Meter(bar,u,u.Health*3<=u.Maximum ? Coral : White);
        }

        // Move the badge alone, never the actor, hit region, ring or HP bar.
        private bool WorkerEdge(Contact worker,Vector2 p,Color tint,out Vector2 foot)
        {
            foot=default;
            var lens=ridge!.Lens;
            var ray=lens.ScreenPointToRay(new Vector3(p.x*Scale,(ui.H-p.y)*Scale,0));
            float nearest=Vector3.Distance(ray.origin,ridge.Member(worker)+Vector3.up*RidgeField.Height(view!,worker));
            Bounds front=default;
            foreach (var site in ridgeShelters)
                if (site.IntersectRay(ray,out float hit) && hit<nearest) { nearest=hit; front=site; }
            if (front.size.x==0) return false;
            float left=ui.W,right=0;
            var lo=front.min;
            var hi=front.max;
            for (int k=0;k<8;k++)
            {
                var corner=new Vector3((k&1)==0 ? lo.x : hi.x,(k&2)==0 ? lo.y : hi.y,(k&4)==0 ? lo.z : hi.z);
                var pixel=lens.WorldToScreenPoint(corner);
                if (pixel.z<lens.nearClipPlane) return false;
                left=Mathf.Min(left,pixel.x/Scale);
                right=Mathf.Max(right,pixel.x/Scale);
            }
            float sign=p.x-left<right-p.x ? -1 : 1;
            for (int i=0;i<6;i++)
            {
                float flank=i<3 ? sign : -sign;
                var edge=new Vector2(flank>0 ? right+40 : left-40,p.y+(i%3==1 ? -23 : i%3==2 ? 23 : 0));
                var badge=new Rect(edge.x-33,edge.y-10,66,20);
                if (!RidgeSpace(badge)) continue;
                Vector2 end=edge-Vector2.right*(flank*33);
                Vector2 line=end-p;
                int dots=Mathf.Clamp(Mathf.CeilToInt(line.magnitude/9),2,32);
                for (int j=1;j<dots;j++) ui.Fill(Center(p+line*(j/(float)dots),2),tint);
                ui.Edge(Center(p,5),tint,1);
                foot=edge;
                return true;
            }
            return false;
        }

        private void RidgeBody(Contact u,Vector2 p,float r,float radius,bool chosen,Color tint)
        {
            // Keep the physical machine at scale. Retire oversized selection
            // rings smoothly before they obscure the inspection view.
            float ringAlpha=chosen ? Mathf.InverseLerp(.52f,.32f,2*r/ui.H) : 0;
            if (ringAlpha>0)
            {
                Rect ring=ui.Actual(Center(p,r*2));
                Color stroke=White.linear;
                stroke.a=ringAlpha;
                GUI.DrawTexture(ring,Texture2D.whiteTexture,ScaleMode.StretchToFill,true,0,
                    stroke,Mathf.Max(1,Scale*(r<6 ? 1 : 2)),ring.width*.5f);
            }
            if (u.Kind==Hull.Lead)
            {
                float alpha=Mathf.InverseLerp(28,10,radius);
                if (alpha<=0) return;
                Color shadow=Ink;
                shadow.a=tint.a=alpha;
                ui.Edge(Center(p,2*(r+5)),shadow,4);
                ui.Edge(Center(p,2*(r+4)),tint,2);
                return;
            }
            if (r>ui.H*.25f || !RidgeStats.Mobile(u.Kind)) return;
            // Foot badges use opposite contrast for workers and fighters. They
            // do not alter the unit silhouette, projection or picking radius.
            bool worker=u.Kind==Hull.Worker;
            bool small=radius<7.5f;
            float size=small ? 14 : 17;
            var foot=new Vector2(p.x,p.y+r+size*.5f+1);
            float width=size;
            if (worker && !small && WorkerEdge(u,p,tint,out var edge))
            {
                foot=edge;
                width=64;
            }
            var badge=new Rect(foot.x-width*.5f,foot.y-size*.5f,width,size);
            var border=new Rect(badge.x-1,badge.y-1,width+2,size+2);
            ridgePins.Add(border);
            ui.Fill(border,Ink);
            bool scout=u.Kind==Hull.Scout;
            if (!worker && !scout) ui.Fill(badge,tint);
            ui.Text(badge,worker ? (width>size ? "W behind" : "W") : scout ? "S" : u.Kind==Hull.Heavy ? "H" : "G",
                small ? 11 : 13,worker || scout ? tint : Ink,true,TextAnchor.MiddleCenter);
            if (worker && u.Seat==view?.Seat && u.AmmoPack>0)
            {
                ui.Fill(new Rect(badge.x,badge.yMax-2,width,3),Amber);
                ui.Fill(new Rect(badge.x+width*.45f,badge.yMax-3,2,5),Ink);
            }
            else if (worker && u.Seat==view?.Seat && u.Cargo>0)
                ui.Fill(new Rect(badge.x,badge.yMax-1,width,2),u.CargoKind==1 ? Amber : White);
        }
    }
}
