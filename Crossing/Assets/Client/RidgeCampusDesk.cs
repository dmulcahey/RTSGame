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
            SitePhase.Moving => k.Target==RidgeMap.BayInner?"Rolling inward":"Rolling outward",
            SitePhase.Cold => side!=Side.FarShore?"Choose a supply":
                k.Radial==RidgeMap.BayInner?"At inner berth":k.Radial==RidgeMap.BayOuter?"At outer berth":"Between berths",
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

        private static bool EmptyWorker(Contact c)=>c.BoardingId==0 &&
            CampusReport.EmptyWorker(c.Kind,c.Cargo,c.Scrap,c.AmmoPack);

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
            if(k.Phase==SitePhase.None || !CanCommand || planning) return;
            bool fs=v.Own==Side.FarShore;
            var cfg=v.Config;
            string state=CampusStatus(k,v.Own);
            CommandTab(CommandTool.Works, "V", "Works", ToggleCampus, campusOpen, state, !k.Online || k.Arrears>0);
            if(!campusOpen) return;
            bool Fresh()=>campusOpen && CanCommand && !planning && view!=null && view.Layout.Fingerprint==v.Layout.Fingerprint &&
                view.ConfigRevision==v.ConfigRevision && view.Seat==v.Seat && view.HomeWorks.Phase==k.Phase &&
                view.HomeWorks.Target==k.Target && view.HomeWorks.Builder==k.Builder &&
                (k.Phase!=SitePhase.Cold || view.HomeWorks.Radial==k.Radial);
            void Issue(WorksAction action,int actor)
            {
                if(!Fresh() || view==null) return;
                if(actor>0)
                {
                    var c=RidgeSelection.Find(view,actor);
                    if(c==null || c.Seat!=v.Seat || !selected.Contains(actor) ||
                        (action==WorksAction.Attack?!CanFireAtWorks(view,c):!EmptyWorker(c))) return;
                    if(action==WorksAction.TravelOrBuild && view.Stock<view.Config.WorksBuildPrice) return;
                }
                if(Send(new Directive(Maneuver.Found,actor,(int)action)))
                {
                    requestedCampus=k;
                    Acknowledge(action==WorksAction.Attack?"Attack sent to the selected gun.":"Works order sent.");
                    campusNotice=action==WorksAction.Attack?null:message;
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
            bool idle=false,sponsor=false;
            foreach(var a in v.Units)
            {
                if(a.Seat!=v.Seat || a.Health<=0) continue;
                idle|=OpeningWorker(a);
                sponsor|=a.BuildTicks==0 && RidgeStanding.Producer(a.Kind);
                if(!selected.Contains(a.Id)) continue;
                if(worker==0 && EmptyWorker(a)) worker=a.Id;
                if(gun==0 && CanFireAtWorks(v,a)) gun=a.Id;
            }
            ui.Card(new Rect(16,158,577,379));
            void Row(int y,string text,Color tint,int size=16)=>ui.Fit(new Rect(31,y,549,25),text,size,tint);
            void Key(int col,int y,string title,WorksAction action,int actor=0,bool allow=true)
            {
                ui.Button(new Rect(30+col*279,y,269,34),title,()=>Issue(action,actor),enabled:allow,size:16);
            }
            Row(166,fs?"FAR SHORE    /    MOBILE FOUNDRY":"CUSTODIANS    /    TERRACE",Mint,17);
            ui.Button(new Rect(420,164,158,32),"Locate works",()=>Frame(true),size:16);
            Row(198,$"{state}    ·    {k.Health} / {k.Max} HP    ·    "+(sponsor?"Support only":"Needs a finished HQ or depot"),sponsor?White:Amber,17);
            if(k.Phase==SitePhase.Cold || k.Phase==SitePhase.Moving)
            {
                if(fs)
                {
                    bool moving=k.Phase==SitePhase.Moving;
                    bool inner=k.Radial==RidgeMap.BayInner;
                    int target=moving?k.Target:inner?RidgeMap.BayOuter:RidgeMap.BayInner;
                    float seconds=Math.Abs(target-k.Radial)/(float)cfg.WorksSpeed;
                    Row(231,$"Outer {cfg.WorksStock} ore    ·    Inner {cfg.WorksPrime} ore    ·    Both free    ·    +{cfg.WorksPower} MW",White);
                    Row(257,$"{(target==RidgeMap.BayInner?"Inward":"Outward")} trip {seconds:0.#} s   ·   Anchor in {JobTime(cfg.WorksSeat)}   ·   Gather while moving.",Quiet);
                    Row(283,"Anchoring locks your berth. Loads pay only after it completes.",Amber);
                    if(moving || !k.AtBerth)
                    {
                        Key(0,319,moving?"Stop here":"Continue inward",moving?WorksAction.Cancel:WorksAction.TravelOrBuild);
                        Key(1,319,moving?"Reverse course":"Return outward",WorksAction.Reverse);
                    }
                    else
                    {
                        Key(0,319,inner?$"Anchor inner   ·   {cfg.WorksPrime} ore":$"Anchor outer   ·   {cfg.WorksStock} ore",WorksAction.Commission,allow:sponsor);
                        Key(1,319,inner?"Travel outward":"Travel inward",WorksAction.TravelOrBuild);
                    }
                    Row(359,$"{v.Stock} alloy available    ·    {k.Radial*.001f:F1} m from the river axis",Quiet);
                }
                else
                {
                    int due=cfg.WorksBuildPrice-v.Stock;
                    Row(231,$"Civic    ·    {cfg.WorksStock} raw    ·    +{cfg.WorksPower} MW    ·    Residents need {cfg.WorksReserve} MW.",White);
                    Row(257,cfg.WorksReserve>cfg.WorksPower ? "Demand exceeds output. Civic debt will block the racks." :
                        cfg.CoverPerGuard==0 ? "Civic supply draws on grid power before training." :
                        "With power, sheltered workers help defend posts on Hold.",cfg.WorksReserve>cfg.WorksPower?Amber:Quiet);
                    Row(283,$"Independent    ·    {cfg.WorksPrime} raw    ·    +{cfg.WorksPower} MW with no civic demand.",White);
                    Key(0,319,"Connect civic   ·   free",WorksAction.Commission,allow:sponsor);
                    Key(1,319,$"Independent   ·   {cfg.WorksBuildPrice} alloy",WorksAction.TravelOrBuild,worker,sponsor && worker!=0 && due<=0);
                    string need=due>0?$"Gather {due} more for independent works." :
                        worker==0?"Select an empty worker.":$"Worker #{worker} can build.";
                    Row(355,$"{v.Stock} alloy available    ·    {need}",White);
                    Row(375,"Your choice becomes permanent when work is complete.",Amber);
                }
            }
            else if(k.Busy || k.Phase==SitePhase.Disabled)
            {
                int cost=k.RecoveryCost(cfg);
                if(k.Busy)
                {
                    Row(238,k.Builder==0?"The site crew needs a surviving producer.":$"Worker #{k.Builder}   ·   {k.Quote} alloy held   ·   Work starts on arrival.",White);
                    ui.Fill(new Rect(31,280,543,7),Hair);
                    ui.Fill(new Rect(31,280,543*(1-(float)k.Left/k.Total),7),Mint);
                    Row(291,$"{k.Left/(float)Duel.Rate:F1} s of work left   ·   Cancellation returns escrow.",Quiet);
                    Key(0,326,"Cancel work",WorksAction.Cancel);
                }
                else
                {
                    Row(242,"Rebuild with an empty worker and a surviving HQ or depot.",Quiet);
                    Row(273,$"{v.Stock} alloy available   ·   Previously spent stock stays spent.",White);
                    Key(0,319,$"Rebuild   ·   {cost} alloy",WorksAction.Rebuild,worker,sponsor && worker!=0 && v.Stock>=cost);
                }
            }
            else
            {
                Row(234,$"Reserve {k.Rack} raw   ·   Grid {v.PowerUsed} / {v.PowerSupply} MW   ·   Site +{cfg.WorksPower} MW",White);
                if(fs)
                {
                    Row(265,k.Builder==0?"Select an empty worker to work the northern ore face.":$"Worker #{k.Builder} assigned to the northern ore face.",Quiet);
                    if(k.Builder==0) Key(0,306,"Harvest northern ore",WorksAction.Harvest,worker,sponsor && worker!=0 && k.HasNorthernOre(v.Own));
                    else Key(0,306,"Release worker",WorksAction.Cancel);
                    Row(353,"Alloy arrives only when a worker unloads at the ring.",Quiet);
                }
                else
                {
                    Row(266,k.Independent?"Independent supply. No residential demand.":$"Residential demand {cfg.WorksReserve} MW    ·    Missed service {k.Arrears} ticks",k.Arrears>0?Amber:Quiet);
                    Row(298,$"Each delivered alloy load draws up to {cfg.WorksRelease} raw from the racks.",White);
                    Row(330,k.Arrears==0?"Alloy still requires physical delivery." :
                        cfg.WorksReserve>cfg.WorksPower?"Civic demand exceeds site output. Racks are offline." :
                        "Reduce demand to clear service debt and reopen the racks.",Quiet);
                }
            }
            ui.Fill(new Rect(31,401,546,1),Hair);
            var e=v.AwayWorks;
            if(e.Phase!=SitePhase.None)
            {
                Row(409,$"Spotted support    ·    {e.Health} / {e.Max} HP",Coral);
                ui.Button(new Rect(30,442,269,33),"View target",()=>Frame(false),size:16);
                Key(1,442,gun>0?$"Attack with #{gun}":"Select a gun in range",WorksAction.Attack,gun,gun!=0);
            }
            else Row(423,"Scout the opposite terrace to find hostile support.",Quiet);
            int alloy=firstOrdersDismissed || !idle || v.Delivered!=0 || v.AlloyFraction!=0 ? -1 : OpeningAlloy(v);
            if (alloy<0) Row(492,"Destroy every completed enemy HQ, depot and post to win.",Quiet,15);
            else
            {
                Row(492,"Find idle workers, then right-click Alloy.",Quiet,15);
                ui.Button(new Rect(420,487,158,34),"Find alloy",()=>
                {
                    if(!Fresh() || view==null || firstOrdersDismissed || alloy!=OpeningAlloy(view) ||
                        !Array.Exists(view.Units,u=>u.Seat==v.Seat && u.Health>0 && OpeningWorker(u))) return;
                    ToggleCampus();
                    FocusFirstOrder(view,FirstFocus.Alloy,alloy);
                },size:15);
            }
        }
    }
}
