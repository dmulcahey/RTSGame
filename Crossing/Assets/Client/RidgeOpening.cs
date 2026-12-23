#nullable enable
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
            if (!works) return "Right-click Alloy with a worker to gather.";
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
            bool works=adminNext.WorksEnabled && (board==null || board.Extended);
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
                v.Layout.WorldScale ? "Deploy or choose HQ and crew." : "Deploy or choose Place HQ." :
                "Keep a completed HQ, depot or tower.";
            ui.Fit(new Rect(x+12,y+73,616,22),OpeningBudget(v.Config,v.Stock)+" · "+placement,
                15,Quiet,false,TextAnchor.MiddleCenter);
        }

        // Recompute from the seat's last report, even after a skipped snapshot.
        // Only dismissal persists. No timer, simulated progress or wallet deltas.
        private enum FirstFocus { None, Works, Alloy, Follow, Select, Resume, Build, Complete }

        private static int OpeningAlloy(DuelView v)
        {
            int home=RidgeLayout.HomeNode(v.HomePad);
            if (RidgeSelection.KnownNode(v,home) && v.Remaining[home]>0) return home;
            for (int i=0;i<v.Layout.SiteTotal;i++)
            {
                var site=v.Layout.Site(i);
                if (site.Seat==v.Seat && !RidgeLayout.IsRare(site.Type) &&
                    RidgeSelection.KnownNode(v,i) && v.Remaining[i]>0) return i;
            }
            return -1;
        }

        private (FirstFocus Focus,int Id,string Title,string Detail,string Link) FirstOrder(DuelView v)
        {
            if (firstOrdersDismissed || !CanCommand || clean || planning || placement.HasValue ||
                campusOpen || tacticsOpen || crossingsOpen || ordersOpen || utilitiesOpen || rosterOpen) return default;
            var works=v.HomeWorks;
            bool fs=v.Own==Side.FarShore;
            var facts=Overview(v);
            var group=CountRidge(v);
            if(facts.Waiting || group.Directing) return default;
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
                string load=marching.CargoKind==1 ? "rare" : "alloy";
                return (FirstFocus.Follow,marching.Id,$"{marching.Cargo} {load} aboard",
                    $"{Mathf.Sqrt(dx*dx+dy*dy)*.001f:0.#} m to destination","Follow");
            }
            bool alloy=v.Delivered>0 || v.AlloyFraction>0;
            bool paid=alloy || v.DeliveredRare>0 || v.RareFraction>0;
            string receipt=alloy ? StockAmount(v.Delivered,v.AlloyFraction)+" alloy credited" :
                paid ? StockAmount(v.DeliveredRare,v.RareFraction)+" rare credited" : "";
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
            string detail=works.Phase==SitePhase.Cold ? $"{Shortcut(RidgeKey.Campus)} · Civic free or +{due} for plant" :
                alloy ? $"Depot {price} · {price-v.Stock} alloy short" :
                paid ? "Worker · Right-click Alloy." : "Send idle workers to haul.";
            return (FirstFocus.Alloy,node,paid?receipt:"Right-click Alloy to gather",detail,"Find alloy");
        }

        private void DrawFirstOrders(DuelView v,Rect area)
        {
            var cue=FirstOrder(v);
            if (cue.Focus==FirstFocus.Complete) { firstOrdersDismissed=true; return; }
            if (cue.Focus==FirstFocus.None || dragging) return;
            ui.Surface(area);
            ui.Fit(new Rect(area.x+8,area.y,area.width-195,19),cue.Title,15,Mint,true);
            ui.Fit(new Rect(area.x+8,area.y+18,area.width-195,19),cue.Detail,14,White,minimum:12);
            var link=new Rect(area.xMax-183,area.y,109,area.height);
            var dismiss=new Rect(link.xMax,area.y,74,area.height);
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
            },binding:new HudTarget(cue.Id,(int)cue.Focus,revision:v.ConfigRevision));
            CommandKey(dismiss,"Dismiss","",()=>firstOrdersDismissed=true);
        }

        // Focus is an explicit click. The real orders still go through V or
        // the normal world resolver, including its placement and fee checks.
        private void FocusFirstOrder(DuelView v,FirstFocus focus,int id)
        {
            if (focus==FirstFocus.Works)
            {
                var site=v.HomeWorks.Point(v.Layout,v.BankOf(v.Seat));
                ridge!.CameraPath.SurveyFocus(site.X,site.Y,true);
                ToggleCampus();
            }
            else if (focus==FirstFocus.Alloy)
            {
                var facts=Overview(v);
                if(facts.AvailableWorkers>0) selected.Clear();
                for(int i=0;i<facts.AvailableWorkers;i++) selected.Add(facts.AvailableWorker(i));
                var node=v.Layout.Site(id);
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
