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
            if(planning && !v.Layout.WorldScale || !CanCommand || ridge==null || !ridge.PickSupport(v,pixel))return false;
            if(!campusOpen) ToggleCampus();
            return campusOpen;
        }
        private void ToggleCampus()
        {
            if(!CanCommand || view==null || view.HomeWorks.Phase==SitePhase.None || planning && !view.Layout.WorldScale) return;
            CancelBuild();
            campusOpen=!campusOpen;
            tacticsOpen=crossingsOpen=ordersOpen=utilitiesOpen=rosterOpen=clean=dragging=false;
            painted=Sheet.None;
        }
        private static string CampusStatus(CampusReport k,Side side,bool free) => k.Phase switch {
            SitePhase.Moving when free => "Foundry moving",
            SitePhase.Cold when free && side==Side.FarShore => "Anchor or move",
            SitePhase.Seating when k.Pending => "Worker en route",
            SitePhase.Moving => k.Target==RidgeMap.BayInner?"Rolling inward":"Rolling outward",
            SitePhase.Cold => side!=Side.FarShore?"Choose a supply":
                k.Radial==RidgeMap.BayInner?"At inner berth":k.Radial==RidgeMap.BayOuter?"At outer berth":"Between berths",
            SitePhase.Disabled => "Offline · send worker",
            SitePhase.Rebuilding => "Rebuilding",
            SitePhase.Seating => k.Independent?"Constructing":side==Side.FarShore?"Seating ring":"Connecting",
            SitePhase.Active => k.Arrears>0?"Civic debt":side==Side.FarShore?"Kiln online":"Civic link online",
            SitePhase.Isolated => "Independent works", _ => ""
        };
        // WorksAction.Attack has no target slot. Only a paired board
        // supports that order, and it requires a currently reported site.
        private static int SpottedWorks(DuelView v)
        {
            if(v.SeatCount==RidgeCapacity.PairedSeats)
                for(int seat=0;seat<v.SeatCount;seat++)
                    if(v.Hostile(seat) && v.WorksFor(seat).Phase!=SitePhase.None) return seat;
            return -1;
        }

        private static bool CanFireAtWorks(DuelView v,Contact a)
        {
            int owner=SpottedWorks(v);
            if(owner<0) return false;
            var enemy=v.WorksFor(owner);
            if(enemy.Health<=0 || !RidgeStats.Mobile(a.Kind) || a.State!=Work.Idle || a.Damage<=0 ||
                a.Kind==Hull.Heavy && a.Rounds==0) return false;
            if(v.Layout.WorldScale) return enemy.Phase!=SitePhase.None && RidgeTargeting.WithinWorks(v,a);
            var p=enemy.Face(v.Layout,owner,v.FactionOf(owner),a.X,a.Y);
            long dx=a.X-p.X,dy=a.Y-p.Y;
            return dx*dx+dy*dy <= (long)a.Reach*a.Reach && v.Layout.FireLine(a.X,a.Y,p.X,p.Y);
        }

        private static bool EmptyWorker(Contact c) => RidgeSeatOverview.EmptyWorker(c);

        private static bool CampusStillValid(DuelView v,Directive d)
        {
            var k=v.HomeWorks;
            if (k.Phase==SitePhase.None) return false;
            var actor=RidgeSelection.Find(v,d.Unit);
            if (d.Unit!=0 && (actor==null || actor.Seat!=v.Seat)) return false;
            return (WorksAction)d.X switch
            {
                WorksAction.Attack=>actor!=null && CanFireAtWorks(v,actor),
                WorksAction.Cancel=>k.Phase==SitePhase.Moving || k.Busy || k.Builder!=0,
                WorksAction.Reverse=>k.Phase==SitePhase.Moving,
                WorksAction.Commission=>k.Phase==SitePhase.Cold &&
                    (v.Own!=Side.FarShore || CampusReport.AnchorPreview(v).Length==0),
                WorksAction.Harvest=>actor!=null && EmptyWorker(actor) && k.HasNorthernOre(v.Own),
                WorksAction.Rebuild=>actor!=null && EmptyWorker(actor) && k.Phase==SitePhase.Disabled,
                _=>false
            };
        }

        private static string HouseholdForecast(DuelView v)
        {
            int now=Crossing.RidgeActions.HouseholdDemand(v.Config,v.Tick);
            int change=Crossing.RidgeActions.HouseholdTransition(v.Config,v.Tick);
            int next=Crossing.RidgeActions.HouseholdDemand(v.Config,change);
            return now==next ? $"Residents need {now} MW" :
                $"Residents {now} MW now · {next} MW in {JobTime(change-v.Tick)}";
        }

        internal static readonly Rect CampusCard=new(16,158,577,379);
        private bool ShowCampus(DuelView v)=>v.HomeWorks.Phase!=SitePhase.None && CanCommand &&
            (!planning || v.Layout.WorldScale);

        // Resolve a stale placement before reserving either card. A cancelled
        // gesture must not hide a strip of field until the following repaint.
        private void PrepareCampusCard(DuelView v)
        {
            if(!campusOpen || !CanCommand || planning && !v.Layout.WorldScale || !v.Layout.FreePlacement)
                ClearCampusSite();
            else if(PlacingCampus) CheckCampusSite(v);
        }

        private void DrawCampus(DuelView v)
        {
            var k=v.HomeWorks;
            bool free=v.Layout.FreePlacement;
            string state=CampusStatus(k,v.Own,free);
            if(campusOpen && CanCommand && (!planning || v.Layout.WorldScale) && free) ObserveCampusTravel(k);
            if(campusNotice!=null)
            {
                if(!ReferenceEquals(message,campusNotice)) { campusNotice=null; campusRequest=null; }
                else if(campusRequest.HasValue) ObserveCampusSite(v,campusRequest.Value);
                else if(k.Phase!=requestedCampus.Phase || k.Target!=requestedCampus.Target || k.Builder!=requestedCampus.Builder ||
                    k.TargetX!=requestedCampus.TargetX || k.TargetY!=requestedCampus.TargetY || k.Pending!=requestedCampus.Pending)
                {
                    message=k.Builder!=0?$"Worker #{k.Builder} assigned to works.":state;
                    campusNotice=null;
                }
            }
            if(!ShowCampus(v)) return;
            bool fs=v.Own==Side.FarShore;
            var cfg=v.Config;
            string tab=CompactCommands ? k.Phase switch
            {
                SitePhase.Active when k.Arrears==0 && !fs=>"Civic online",
                SitePhase.Disabled=>"Offline",
                SitePhase.Isolated=>"Independent",
                SitePhase.Cold when !fs=>"Pick supply",
                SitePhase.Cold when free=>"Anchor",
                SitePhase.Moving=>"Moving",
                SitePhase.Seating when k.Pending=>"En route",
                _=>state
            } : state;
            CommandTab(CommandTool.Works, Shortcut(RidgeKey.Campus), "Works", ToggleCampus, campusOpen, tab, !k.Online || k.Arrears>0);
            if(!campusOpen) return;
            if(PlacingCampus) { DrawCampusSite(v); return; }
            bool Fresh()=>campusOpen && CanCommand && (!planning || v.Layout.WorldScale) && view!=null && view.Layout.Fingerprint==v.Layout.Fingerprint &&
                view.ConfigRevision==v.ConfigRevision && view.Seat==v.Seat && view.HomeWorks.Phase==k.Phase &&
                view.HomeWorks.Heading==k.Heading && view.HomeWorks.TargetHeading==k.TargetHeading &&
                view.HomeWorks.Target==k.Target && view.HomeWorks.Builder==k.Builder &&
                view.HomeWorks.Pending==k.Pending && view.HomeWorks.TargetX==k.TargetX && view.HomeWorks.TargetY==k.TargetY &&
                (k.Phase!=SitePhase.Cold || view.HomeWorks.Point(view.Layout,view.BankOf(view.Seat))==k.Point(v.Layout,v.BankOf(v.Seat)));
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
                if(free && fs && action==WorksAction.Commission)
                {
                    string reason=CampusReport.AnchorPreview(view);
                    if(reason.Length>0) { Notice(reason); return; }
                }
                if(SendField(new Directive(Maneuver.Found,actor,(int)action)))
                {
                    if (planning) { PlannedNotice(); return; }
                    campusRequest=null;
                    requestedCampus=k;
                    Acknowledge(action==WorksAction.Attack?"Attack sent to the selected gun.":"Works order sent.");
                    campusNotice=action==WorksAction.Attack?null:message;
                }
            }
            void Frame(bool own)
            {
                if(!Fresh() || view==null) return;
                int owner=own ? view.Seat : SpottedWorks(view);
                if(owner<0) return;
                var target=view.WorksFor(owner);
                if(target.Phase==SitePhase.None) return;
                var p=target.Point(view.Layout,view.BankOf(owner));
                ridge!.CameraPath.SurveyFocus(p.X,p.Y,true);
                ToggleCampus();
            }
            int worker=0,gun=0;
            var facts=Overview(v);
            bool idle=facts.AvailableWorkers>0,sponsor=facts.Producer!=null;
            foreach(int row in selectedRows)
            {
                var a=v.Units[row];
                if(a.Health<=0) continue;
                if(worker==0 && EmptyWorker(a)) worker=a.Id;
                if(gun==0 && CanFireAtWorks(v,a)) gun=a.Id;
            }
            ui.Card(CampusCard);
            void Row(int y,string text,Color tint,int size=16)=>ui.Fit(new Rect(31,y,549,25),text,size,tint);
            void Key(int col,int y,string title,WorksAction action,int actor=0,bool allow=true)
            {
                ui.Button(new Rect(30+col*279,y,269,34),title,()=>Issue(action,actor),enabled:allow,size:16,
                    binding:new HudTarget(actor,(int)action,k.Target,(int)k.Phase,v.ConfigRevision));
            }
            void SiteKey(string title,int actor,bool allow)
            {
                ui.Button(new Rect(309,319,269,34),title,()=>
                {
                    if(Fresh() && view!=null) BeginCampusSite(view,actor);
                },enabled:allow,size:16,binding:new HudTarget(actor,revision:v.ConfigRevision));
            }
            void ViewGoal(int y)
            {
                ui.Button(new Rect(309,y,269,34),"View destination",()=>
                {
                    if(!Fresh() || ridge==null) return;
                    ridge.CameraPath.SurveyFocus(k.TargetX,k.TargetY,true);
                },size:16,binding:new HudTarget(v.Seat,target:k.TargetX,state:k.TargetY));
            }
            Row(166,fs?"FAR SHORE    /    MOBILE FOUNDRY":
                k.Pending || k.Independent?"CUSTODIANS    /    PLANT":"CUSTODIANS    /    TERRACE",Mint,17);
            ui.Button(new Rect(420,164,158,32),"Locate works",()=>Frame(true),size:16,binding:new HudTarget(v.Seat));
            Row(198,$"{state}    ·    {k.Health} / {k.Max} HP    ·    "+(sponsor?"Support only":"Needs a finished HQ or depot"),sponsor?White:Amber,17);
            if(k.Phase==SitePhase.Cold || k.Phase==SitePhase.Moving)
            {
                if(fs && free)
                {
                    var p=k.Point(v.Layout,v.BankOf(v.Seat));
                    bool moving=k.Phase==SitePhase.Moving;
                    int x=moving?k.TargetX:p.X,y=moving?k.TargetY:p.Y;
                    string reason=moving?CampusReport.AnchorPreview(v,x,y,k.TargetHeading):CampusReport.AnchorPreview(v);
                    string reserve=reason.Length==0?$"{CampusReserve(v,x,y)} ore":"No anchor";
                    Row(231,$"Folded {WorksSize(v)}    ·    Anchored {WorksSize(v,true)}    ·    +{cfg.WorksPower} MW    ·    Anchor in {JobTime(cfg.WorksSeat)}",White);
                    Row(257,$"{(moving?"Destination":"Here")}    ·    {CampusLocation(v.Layout,x,y)}    ·    {reserve}",White);
                    Row(283,reason.Length>0?reason:"Anchor to refine deliveries. Anchoring locks the location.",Amber);
                    if(moving)
                    {
                        Key(0,319,"Stop here",WorksAction.Cancel);
                        Key(0,359,"Reverse course",WorksAction.Reverse);
                        ViewGoal(359);
                    }
                    else
                    {
                        Key(0,319,"Anchor here   ·   free",WorksAction.Commission,allow:sponsor && reason.Length==0);
                        Row(359,$"Within {RidgeMap.RingDiameter*.001f:g} m of northern alloy   ·   {cfg.WorksPrime} ore     Elsewhere   ·   {cfg.WorksStock} ore",Quiet);
                    }
                    SiteKey(moving?"Change destination…":"Move foundry…",0,true);
                }
                else if(fs)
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
                    Row(231,$"Civic    ·    {cfg.WorksStock} raw    ·    +{cfg.WorksPower} MW    ·    "+HouseholdForecast(v),White);
                    Row(257,cfg.WorksReserve>cfg.WorksPower ? "Peak demand exceeds site output. Unpaid service blocks the racks." :
                        cfg.CoverPerGuard==0 ? "Civic supply draws on grid power before training." :
                        "Sheltered workers help defend posts on Hold while civic service is paid.",cfg.WorksReserve>cfg.WorksPower?Amber:Quiet);
                    Row(283,$"Independent    ·    {cfg.WorksPrime} raw    ·    +{cfg.WorksPower} MW with no civic demand.",White);
                    Key(0,319,"Connect civic   ·   free",WorksAction.Commission,allow:sponsor);
                    bool ready=sponsor && worker!=0 && due<=0;
                    if(free) SiteKey($"Place plant   ·   {cfg.WorksBuildPrice} alloy…",worker,ready);
                    else Key(1,319,$"Independent   ·   {cfg.WorksBuildPrice} alloy",WorksAction.TravelOrBuild,worker,ready);
                    string need=due>0?$"Gather {due} more for independent works." :
                        worker==0?"Select an empty worker.":$"Worker #{worker} can build.";
                    Row(355,$"{v.Stock} alloy available    ·    {need}",White);
                    Row(375,free?$"Choose a {WorksSize(v)} site. Your choice locks at completion.":
                        "Your choice becomes permanent when work is complete.",Amber);
                }
            }
            else if(k.Busy || k.Phase==SitePhase.Disabled)
            {
                int cost=k.RecoveryCost(cfg);
                if(k.Busy)
                {
                    Row(238,k.Builder==0?"The site crew needs a surviving producer.":
                        k.Pending?$"Worker #{k.Builder} en route   ·   {k.Quote} alloy held   ·   {CampusLocation(v.Layout,k.TargetX,k.TargetY)}":
                        free && k.Phase==SitePhase.Seating?$"Worker #{k.Builder} building the plant   ·   {k.Quote} alloy held":
                        $"Worker #{k.Builder}   ·   {k.Quote} alloy held   ·   Work starts on arrival.",White);
                    ui.Fill(new Rect(31,280,543,7),Hair);
                    ui.Fill(new Rect(31,280,543*(1-(float)k.Left/k.Total),7),Mint);
                    Row(291,$"{k.Left/(float)Duel.Rate:F1} s of work left   ·   Cancellation returns escrow.",Quiet);
                    Key(0,326,"Cancel work",WorksAction.Cancel);
                    if(k.Pending) ViewGoal(326);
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
                    string face=free?"foundry reserve":"northern ore";
                    Row(265,k.Rack==0 && k.Builder==0?"Reserve exhausted.":k.Builder==0?$"Select an empty worker to harvest the {face}.":$"Worker #{k.Builder} assigned to the {face}.",Quiet);
                    if(k.Builder==0) Key(0,306,"Harvest "+face,WorksAction.Harvest,worker,sponsor && worker!=0 && k.HasNorthernOre(v.Own));
                    else Key(0,306,"Release worker",WorksAction.Cancel);
                    Row(353,$"Cooling   ·   {Crossing.RidgeActions.FarCooling(v)} hot jobs   ·   Operations   L   for heat and expansion.",Quiet);
                }
                else
                {
                    Row(266,k.Independent?"Independent supply. No residential demand.":
                        HouseholdForecast(v)+$"    ·    Missed service {k.Arrears} ticks",k.Arrears>0?Amber:Quiet);
                    Row(298,$"Each delivered alloy load draws up to {cfg.WorksRelease} raw from the racks.",White);
                    Row(330,k.Arrears==0?"Alloy still requires physical delivery." :
                        "Free grid power to pay down civic debt and reopen the racks.",Quiet);
                }
            }
            ui.Fill(new Rect(31,401,546,1),Hair);
            int opposing=SpottedWorks(v);
            if(opposing>=0)
            {
                var e=v.WorksFor(opposing);
                Row(409,$"Spotted support    ·    {e.Health} / {e.Max} HP",Coral);
                ui.Button(new Rect(30,442,269,33),"View target",()=>Frame(false),size:16,binding:new HudTarget(opposing));
                Key(1,442,gun>0?$"Attack with #{gun}":"Select a gun in range",WorksAction.Attack,gun,gun!=0);
            }
            else Row(423,free?"Scout to locate opposing works.":"Scout the opposite terrace to find hostile support.",Quiet);
            int alloy=firstOrdersDismissed || !idle || v.Delivered!=0 || v.AlloyFraction!=0 ? -1 : OpeningAlloy(v);
            if (alloy<0) Row(492,"Destroy every completed enemy HQ, depot and tower to win.",Quiet,15);
            else
            {
                Row(492,"Find idle workers, then right-click Alloy.",Quiet,15);
                ui.Button(new Rect(420,487,158,34),"Find alloy",()=>
                {
                    if(!Fresh() || view==null || firstOrdersDismissed || alloy!=OpeningAlloy(view) ||
                        Overview(view).AvailableWorkers==0) return;
                    ToggleCampus();
                    FocusFirstOrder(view,FirstFocus.Alloy,alloy);
                },size:15,binding:new HudTarget(v.Seat,target:alloy));
            }
        }
    }
}
