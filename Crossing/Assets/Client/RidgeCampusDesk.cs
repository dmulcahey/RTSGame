#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool campusOpen;
        private string? campusNotice;
        private CampusReport requestedCampus;

        private bool PickSupport(DuelView v,Vector2 pixel)
        {
            if(planning || !CanCommand || ridge==null || !ridge.PickSupport(v,pixel))return false;
            if(!campusOpen) ToggleCampus();
            return campusOpen;
        }
        private void ToggleCampus()
        {
            if(!CanCommand || view==null || view.HomeWorks.Phase==SitePhase.None || planning) return;
            campusOpen=!campusOpen;
            tacticsOpen=crossingsOpen=ordersOpen=utilitiesOpen=rosterOpen=clean=dragging=false;
            painted=Sheet.None;
        }
        private static string CampusStatus(CampusReport k,Side side) => k.Phase switch {
            SitePhase.Moving => k.Target==RidgeMap.BayInner?"Rolling to inner berth":"Rolling to outer berth",
            SitePhase.Cold => side==Side.FarShore?"Anchor to refine":"Choose a supply",
            SitePhase.Disabled => "Offline · send worker",
            SitePhase.Rebuilding => "Rebuilding",
            SitePhase.Seating => k.Independent?"Constructing":side==Side.FarShore?"Seating ring":"Connecting",
            SitePhase.Active => k.Arrears>0?"Civic debt":side==Side.FarShore?"Kiln online":"Civic link online",
            SitePhase.Isolated => "Independent works", _ => ""
        };
        private static bool CanFireAtWorks(DuelView v,Contact a)
        {
            var enemy=v.AwayWorks;
            if(enemy.Health<=0 || !RidgeStats.Mobile(a.Kind) || a.State!=Work.Idle || a.Damage<=0 ||
                a.Kind==Hull.Heavy && a.Rounds==0) return false;
            var p=enemy.Face(v.Layout,1-v.Seat,v.Rival,a.X,a.Y);
            long dx=a.X-p.X,dy=a.Y-p.Y;
            return dx*dx+dy*dy <= (long)a.Reach*a.Reach && v.Layout.FireLine(a.X,a.Y,p.X,p.Y);
        }
        private void DrawCampus(DuelView v)
        {
            var k=v.HomeWorks;
            if(campusNotice!=null)
            {
                if(!ReferenceEquals(message,campusNotice))campusNotice=null;
                else if(k.Phase!=requestedCampus.Phase || k.Target!=requestedCampus.Target || k.Builder!=requestedCampus.Builder)
                {
                    message=k.Builder!=0?$"Worker #{k.Builder} assigned to terrace works.":CampusStatus(k,v.Own);
                    campusNotice=null;
                }
            }
            if(k.Phase==SitePhase.None || !CanCommand || planning || utilitiesOpen || rosterOpen || crossingsOpen || ordersOpen || tacticsOpen) return;
            bool fs=v.Own==Side.FarShore;
            var cfg=v.Config;
            string state=CampusStatus(k,v.Own);
            ui.Button(new Rect(806,119,337,33),campusOpen?"Hide works    V":$"Works   V    ·    {state}",ToggleCampus,
                primary:campusOpen || !k.Online || k.Arrears>0,size:16);
            if(!campusOpen) return;
            bool Fresh()=>campusOpen && CanCommand && !planning && view!=null && view.Layout.Fingerprint==v.Layout.Fingerprint &&
                view.ConfigRevision==v.ConfigRevision && view.Seat==v.Seat && view.HomeWorks.Phase==k.Phase;
            void Issue(int mode,int actor)
            {
                if(!Fresh() || view==null) return;
                if(actor>0)
                {
                    var c=RidgeSelection.Find(view,actor);
                    if(c==null || c.Seat!=v.Seat || !selected.Contains(actor) ||
                        (mode==5?!CanFireAtWorks(view,c):c.Kind!=Hull.Worker || c.AmmoPack>0 || c.Cargo>0)) return;
                }
                if(Send(new Directive(Maneuver.Found,actor,mode)))
                    {
                        requestedCampus=k;
                        Acknowledge(mode==5?"Attack sent to the selected gun.":"Works order sent.");
                        campusNotice=mode==5?null:message;
                    }
            }
            void Frame(bool own)
            {
                if(!Fresh() || view==null) return;
                var target=own?view.HomeWorks:view.AwayWorks;
                if(target.Phase==SitePhase.None) return;
                var p=target.Point(view.Layout,own?v.Seat:1-v.Seat);
                ridge!.CameraPath.SurveyFocus(p.X,p.Y,true);
                ToggleCampus();
            }
            int worker=0,gun=0;
            foreach(var a in v.Units)
            {
                if(a.Seat!=v.Seat || !selected.Contains(a.Id))continue;
                if(worker==0 && a.Kind==Hull.Worker && a.Cargo==0 && a.AmmoPack==0 && a.BoardingId==0) worker=a.Id;
                if(gun==0 && CanFireAtWorks(v,a)) gun=a.Id;
            }
            ui.Card(new Rect(16,158,577,379));
            void Row(int y,string text,Color tint,int size=16)=>ui.Text(new Rect(31,y,549,25),text,size,tint);
            void Key(int col,int y,string title,int mode,int actor=0,bool allow=true)
            {
                ui.Button(new Rect(30+col*279,y,269,34),title,()=>Issue(mode,actor),enabled:allow,size:16);
            }
            Row(166,fs?"FAR SHORE    /    TRAVELLING SHOP":"CUSTODIANS    /    TERRACE",Mint,17);
            ui.Button(new Rect(420,164,158,32),"View support",()=>Frame(true),size:16);
            Row(198,$"{state}    ·    {k.Health} / {k.Max} HP    ·    Support only",White,17);
            if(k.Phase==SitePhase.Cold || k.Phase==SitePhase.Moving)
            {
                if(fs)
                {
                    bool moving=k.Phase==SitePhase.Moving;
                    bool inner=k.Radial==RidgeMap.BayInner, outer=k.Radial==RidgeMap.BayOuter;
                    Row(231,"The surveyor and founding kit are reserved. Both berths are free.",Quiet);
                    Row(257,$"Outer ore {cfg.WorksStock}    ·    Inner ore {cfg.WorksPrime}    ·    Site power +{cfg.WorksPower} MW",White);
                    Row(283,"Anchor permanently at a berth to process waiting loads.",Amber);
                    if(moving || !inner && !outer)
                    {
                        Key(0,319,moving?"Stop here":"Continue inward",moving?3:2);
                        Key(1,319,moving?"Reverse course":"Return outward",7);
                    }
                    else
                    {
                        Key(0,319,inner?$"Anchor inner   ·   {cfg.WorksPrime} ore":$"Anchor outer   ·   {cfg.WorksStock} ore",1);
                        Key(1,319,inner?"Travel outward":"Travel inward",2);
                    }
                    Row(359,$"26 m folded   ·   35 m ring   ·   {k.Radial*.001f:F1} m from the river axis",Quiet);
                }
                else
                {
                    Row(231,$"Civic   ·   Free   ·   {cfg.WorksStock} raw   ·   Residents need {cfg.WorksReserve} MW.",White);
                    Row(257,"Linked workers protect held shelters while service is current.",Quiet);
                    Row(283,$"Independent   ·   {cfg.WorksPrime} raw   ·   +{cfg.WorksPower} MW without civic demand.",White);
                    Key(0,319,"Connect civic   ·   free",1);
                    Key(1,319,$"Build   ·   {cfg.WorksBuildPrice} alloy",2,worker,worker!=0 && v.Stock>=cfg.WorksBuildPrice);
                    Row(359,worker==0?"Select an empty worker for independent works.":$"Worker #{worker}    ·    {v.Stock} alloy available    ·    One permanent choice",Amber);
                }
            }
            else if(k.Busy || k.Phase==SitePhase.Disabled)
            {
                int cost=k.Committed?cfg.WorksRecovery:0;
                if(k.Busy)
                {
                    Row(238,k.Builder==0?"The site crew needs a surviving producer.":$"Worker #{k.Builder}   ·   {k.Quote} alloy held   ·   Work starts on arrival.",White);
                    ui.Fill(new Rect(31,280,543,7),Hair);
                    ui.Fill(new Rect(31,280,543*(1-(float)k.Left/k.Total),7),Mint);
                    Row(291,$"{k.Left/(float)Duel.Rate:F1} s of work left   ·   Cancellation returns escrow.",Quiet);
                    Key(0,326,"Cancel work",3);
                }
                else
                {
                    Row(242,"Rebuild with an empty worker and a surviving HQ or depot.",Quiet);
                    Row(273,$"{v.Stock} alloy available   ·   Previously spent stock stays spent.",White);
                    Key(0,319,$"Rebuild   ·   {cost} alloy",4,worker,worker!=0 && v.Stock>=cost);
                }
            }
            else
            {
                Row(234,$"Reserve {k.Rack} raw   ·   Grid {v.PowerUsed} / {v.PowerSupply} MW   ·   Site +{cfg.WorksPower} MW",White);
                if(fs)
                {
                    Row(265,k.Builder==0?"Select an empty worker to work the northern ore face.":$"Worker #{k.Builder} assigned to the northern ore face.",Quiet);
                    if(k.Builder==0) Key(0,306,"Harvest northern ore",6,worker,worker!=0 && k.Rack>0);
                    else Key(0,306,"Release worker",3);
                    Row(353,"Alloy arrives only when a worker unloads at the ring.",Quiet);
                }
                else
                {
                    Row(266,k.Independent?"Independent supply. No residential demand.":$"Residential demand {cfg.WorksReserve} MW    ·    Missed service {k.Arrears} ticks",k.Arrears>0?Amber:Quiet);
                    Row(298,$"Each delivered alloy load draws up to {cfg.WorksRelease} raw from the racks.",White);
                    Row(330,k.Arrears>0?"Reduce demand to clear service debt and reopen the racks.":"Alloy still requires physical delivery.",Quiet);
                }
            }
            ui.Fill(new Rect(31,401,546,1),Hair);
            var e=v.AwayWorks;
            if(e.Phase!=SitePhase.None)
            {
                Row(409,$"Spotted support    ·    {e.Health} / {e.Max} HP",Coral);
                ui.Button(new Rect(30,442,269,33),"View target",()=>Frame(false),size:16);
                Key(1,442,gun>0?$"Attack with #{gun}":"Select a gun in range",5,gun,gun!=0);
            }
            else Row(423,"Scout the opposite terrace to find hostile support.",Quiet);
            Row(492,"Victory still requires destroying every enemy HQ, depot and post.",Quiet,15);
        }
    }
}
