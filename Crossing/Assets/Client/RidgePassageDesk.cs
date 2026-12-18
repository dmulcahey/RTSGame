#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private bool crossingsOpen;
        private int crossing;
        private readonly List<(Rect Box,int Id)> spanTags=new List<(Rect,int)>(RidgeMap.MaxPassages);

        private static string PassageName(int span) => span switch
        {
            0=>"Main", 1=>"Bypass", 2=>"Middle", RidgeMap.SouthSite=>"Outer", _=>"Crossing"
        };

        private static bool NewSpan(int span) => (RidgeMap.OriginalPassages & (1<<span))==0;

        private int PlannedEngineer(int span)
        {
            foreach (var row in plans)
                foreach (var d in row.Orders)
                    if ((d.Action is Maneuver.Engineer or Maneuver.SiteBridge) && d.X==span) return d.Unit;
            return 0;
        }

        private void ToggleCrossings()
        {
            campusOpen=tacticsOpen=false;
            var v=view;
            if (!CanCommand || v==null || v.Passages.Length!=v.Layout.SpanCount) return;
            CancelBuild();
            crossingsOpen=!crossingsOpen;
            rosterOpen=ordersOpen=utilitiesOpen=clean=false;
            painted=Sheet.None;
            if (!crossingsOpen) return;
            crossing=Array.FindIndex(v.Passages,p=>p.Seen && p.Warning>0);
            if (crossing>=0) return;
            foreach (var c in v.Units)
                if (c.Seat==v.Seat && selected.Contains(c.Id) && (uint)c.Span<v.Passages.Length)
                { crossing=c.Span; return; }
            crossing=0;
        }

        // Sight of an edge gives a condition report, but a breach needs a
        // spotter with sight of the centre. Use this seat's published actors.
        private static bool InSpanRange(DuelView v,Contact c,int x,int y,int range)
        {
            long dx=c.X-x,dy=c.Y-y;
            return dx*dx+dy*dy<=(long)range*range && v.Layout.FireLine(c.X,c.Y,x,y);
        }

        private static bool SpanTarget(DuelView v,int span)
        {
            var p=v.Passages[span];
            if (!p.Seen || !p.Open || p.Warning>0) return false;
            if (!v.Config.Fog) return true;
            int y=v.Layout.SpanY(span);
            foreach (var c in v.Units)
                if (c.Seat==v.Seat && c.Health>0 && c.BuildTicks==0 &&
                    InSpanRange(v,c,RidgeLayout.OriginX,y,RidgeTactics.Sight(v,c,RidgeLayout.OriginX,y))) return true;
            return false;
        }

        private static bool SpanGun(Contact c) => RidgeStats.Mobile(c.Kind) &&
            RidgeStanding.Armed(c.Kind) && c.Damage>0;

        private static bool PassageAllowed(DuelView v,Contact u,Directive d)
        {
            if (u.Id!=d.Unit || u.Seat!=v.Seat || u.Health<=0 || u.BuildTicks!=0 ||
                !RidgeStanding.Valid(d.Action,d.Unit,d.X,d.Y) || (uint)d.X>=v.Passages.Length) return false;
            if (d.Action==Maneuver.Breach) return SpanGun(u) && SpanTarget(v,d.X);
            var p=v.Passages[d.X];
            if (d.Action==Maneuver.SiteBridge && (!v.Layout.CanBridge(d.X,d.Y) ||
                p.Built && d.Y!=v.Layout.SpanY(d.X))) return false;
            if (d.Action==Maneuver.Engineer && v.Layout.Wilds && !p.Built) return false;
            return (d.Action is Maneuver.Engineer or Maneuver.SiteBridge) && CanFundBridge(v,u,d.X);
        }

        private static bool CanFundBridge(DuelView v,Contact u,int i)
        {
            if ((uint)i>=v.Passages.Length || u.Seat!=v.Seat || !BridgeWorker(u)) return false;
            var p=v.Passages[i];
            return !p.Open && !(p.Side==v.Seat && p.Builder>0) &&
                v.Stock+u.PaidAlloy>=v.Config.BridgePrice(v.Own,NewSpan(i));
        }

        // Bind the gesture to exactly the IDs in the button's preview.
        // Neither delayed clicks nor plan replay may substitute another crew.
        private void PassageOrder(Maneuver action,int span,List<int> actors)
        {
            var v=view;
            if (v==null || !CanCommand || !crossingsOpen || span!=crossing || actors.Count==0) return;
            foreach (int id in actors)
            {
                var u=RidgeSelection.Find(v,id);
                if (u==null || !selected.Contains(id) || !PassageAllowed(v,u,new Directive(action,id,span)))
                { Notice("Crossing or selection changed. Check the order again."); return; }
            }
            int sent=0;
            foreach (int id in actors)
            {
                if (!Send(new Directive(action,id,span))) break;
                sent++;
            }
            if (sent>0) Acknowledge($"{PassageName(span)}   ·   {sent} of {actors.Count} orders requested.");
        }

        private static string PassageReport(DuelView v,int i)
        {
            var p=v.Passages[i];
            string source=p.Builder>0 ? (p.Side==v.Seat ? $"Your worker #{p.Builder}" : "Rival at work") :
                p.Seen ? "In sight" : p.LastSeen<0 ? "Opening survey" :
                $"Last seen {JobTime(Math.Max(0,v.Tick-p.LastSeen))} ago";
            string state=p.Warning>0 ? (p.Seen ? "Collapse in "+JobTime(p.Warning) : "Collapse warning") :
                p.Open ? $"Open   {p.Health}/{p.Maximum} HP" : p.Builder>0 ? "Assigned" :
                p.Built || !NewSpan(i) ? "Down" :
                v.Layout.Wilds ? "Site choice" : "Gap";
            string site=v.Layout.Wilds && NewSpan(i) && (p.Built || p.Builder>0)
                ? "   "+BridgePosition(v.Layout,ReportedBridgeY(v,i)) : "";
            string label=i==RidgeMap.SouthSite && !p.Built ? "Outer permit" : PassageName(i);
            return $"{label}{site}     ·     {source}     ·     {state}";
        }

        private void PassagePins(DuelView v,Rect card)
        {
            // Use the same local placement and exclusion rectangles as the
            // unit tags. These captions do not take clicks away from the deck.
            var scene=ridge;
            if (scene==null) return;
            spanTags.Clear();
            ridgePins.Add(new Rect(0,0,ui.W,card.y));
            ridgePins.Add(card);
            if (planning) ridgePins.Add(PlanBox);
            for (int j=0;j<v.Passages.Length;j++)
            {
                int i=(crossing+j)%v.Passages.Length;
                if ((PlacingBridge && i==crossing) || (i==RidgeMap.SouthSite && !v.Passages[i].Built &&
                    v.Passages[i].Builder==0 && PlannedEngineer(i)==0)) continue;
                var anchor=RidgeField.SpanPoint(v.Layout,RidgeLayout.OriginX,GuideBridgeY(v,i));
                if (!ui.Project(scene.Lens,anchor,out var point)) continue;
                var p=v.Passages[i];
                Color tint=!p.Seen ? Quiet : p.Warning>0 ? Coral : p.Open ? Mint : Amber;
                string status=p.Builder>0 ? " work" : !p.Seen ? " ?" : p.Warning>0 ? " !" : !p.Open ? " gap" : "";
                RidgeTag(spanTags,i,point,6,PassageName(i)+status,86,tint,true,i==crossing);
            }
        }

        private void DrawCrossings(DuelView v)
        {
            ObserveBridgeOrder(v);
            if (rosterOpen || ordersOpen || utilitiesOpen || v.Passages.Length!=v.Layout.SpanCount) return;
            int held=0,first=0,next=0;
            bool past=false;
            foreach (var u in v.Units)
            {
                if (u.Seat!=v.Seat || !u.RouteHeld || u.Health<=0) continue;
                held++;
                if (first==0) first=u.Id;
                if (past && next==0) next=u.Id;
                if (selected.Contains(u.Id)) past=true;
            }
            int danger=Array.FindIndex(v.Passages,p=>p.Seen && p.Warning>0);
            bool damaged=Array.Exists(v.Passages,p=>p.Seen && p.Open && p.Health<p.Maximum);
            string title=danger>=0 ? PassageName(danger)+" falling" : held>0 ? held==1 ? "1 route held" : $"{held} routes held" :
                crossingsOpen ? "Hide panel" : damaged ? "Bridge damaged" : "Crossings";
            ui.Button(new Rect(232,119,210,33),title+"    K",ToggleCrossings,
                active:crossingsOpen || danger>=0 || held>0 || damaged,size:15);
            if (!crossingsOpen) return;
            if ((uint)crossing>=v.Passages.Length) { ClearBridgeSite(); crossing=0; }
            var card=new Rect(16,158,554,422);
            if (PlacingBridge && !CheckBridgeWorker(v)) ClearBridgeSite();
            int span=crossing,centre=RidgeLayout.OriginX,y=ReportedBridgeY(v,span);
            var p=v.Passages[span];
            bool fresh=NewSpan(span),target=SpanTarget(v,span);
            bool choose=v.Layout.Wilds && fresh && !p.Built && !p.Open && !(p.Builder>0 && p.Side==v.Seat);
            if (choose) DrawBridgeSurvey(v);
            PassagePins(v,card);
            ui.Card(card);
            RosterLine(172,"River crossings",White,18,true);
            ui.Button(new Rect(410,168,144,34),choose ? "View banks" : "View span",()=>
            {
                if (view!=null) ViewBridgeSite(view,span);
            },size:15);
            for (int i=0;i<v.Passages.Length;i++)
            {
                int index=i;
                ui.Button(new Rect(30,213+38*i,524,34),PassageReport(v,i),()=>
                {
                    if (!CanCommand || !crossingsOpen) return;
                    ClearBridgeSite();
                    crossing=index;
                    painted=Sheet.None;
                },active:i==crossing,size:15);
            }
            int price=v.Config.BridgePrice(v.Own,fresh),duration=v.Config.BridgeTicks(v.Own,fresh);
            int planned=PlannedEngineer(span),exposed=0,attacking=0;
            bool threat=false,unloaded=false;
            var guns=new List<int>();
            Contact? worker=null;
            long nearest=long.MaxValue;
            foreach (var u in v.Units)
            {
                if (u.Health<=0 || u.BuildTicks!=0) continue;
                if (u.Seat!=v.Seat)
                {
                    if (p.Seen && RidgeStanding.Armed(u.Kind) &&
                        InSpanRange(v,u,centre,y,v.Config.Reach(u.Kind))) threat=true;
                    continue;
                }
                if (Math.Abs(u.X-centre)<=RidgeMap.GapHalf(span) &&
                    Math.Abs(u.Y-y)<=RidgeLayout.LaneHalfWidth && RidgeStats.Mobile(u.Kind)) exposed++;
                if (u.State==Work.Breach && u.Span==span) { attacking++; continue; }
                if (!selected.Contains(u.Id)) continue;
                if (SpanGun(u)) guns.Add(u.Id);
                if (!BridgeWorker(u)) continue;
                unloaded=true;
                if (!CanFundBridge(v,u,span)) continue;
                var bank=v.Layout.Approach(span,u.X<centre ? 0 : 1);
                long dx=u.X-bank.X,dy=u.Y-bank.Y;
                long distance=dx*dx+dy*dy;
                if (worker!=null && (worker.State==Work.Idle && u.State!=Work.Idle ||
                    (worker.State==Work.Idle)==(u.State==Work.Idle) && distance>=nearest)) continue;
                nearest=distance;
                worker=u;
            }
            bool own=p.Builder>0 && p.Side==v.Seat;
            bool build=!p.Open && !own && planned==0 && worker!=null;
            bool breach=target && guns.Count>0;
            string job=fresh && !p.Built ? "Build" : "Restore";
            string report=p.Warning>0 ? p.Seen ? $"Move off the failing section now.   {exposed} of yours at risk." :
                "Last report warned of collapse. Scout again for current conditions." :
                p.Open ? $"Breach    ·    {attacking} assigned    ·    {exposed} of yours on the break section" :
                own ? $"{job}   ·   Agreed time on site {JobTime(p.Total)}" :
                $"{job}    ·    Current quote {price} alloy    ·    {JobTime(duration)} on site";
            int top=213+38*v.Passages.Length;
            RosterLine(top,report,p.Warning>0 ? Amber : White,15,true);
            if (own)
            {
                var crew=RidgeSelection.Find(v,p.Builder);
                int heldFee=crew?.PaidAlloy??0;
                string hp=crew==null ? "" : $"   ·   {crew.Health}/{crew.Maximum} HP";
                string stage=p.Left==p.Total ? (heldFee>0 ? $"En route   ·   {heldFee} alloy reserved" : "En route") :
                    $"Paid   ·   {(p.Total-p.Left)*100/Math.Max(1,p.Total)}% built   ·   {JobTime(p.Left)} left";
                RosterLine(top+27,$"Worker #{p.Builder}{hp}    ·    {stage}",Mint);
            }
            else RosterLine(top+27,p.Builder>0 ? "Opposing worker building at the crossing." :
                planned!=0 ? $"Worker #{planned} assigned in your plan." :
                p.Warning>0 ? "New routes avoid the threatened section." :
                p.Open ? $"At zero HP the evacuation window is {JobTime(v.Config.CollapseTicks)}." :
                choose ? BridgeRange(v.Layout,span) : "Alloy is reserved on dispatch and spent when work begins.",Quiet);
            RosterLine(top+54,PlacingBridge ? BridgePreviewLabel(v) :
                threat ? "A visible enemy weapon covers the centre." :
                choose ? "Reserve alloy on dispatch. Work at the bank spends it." :
                own ? "Scout the far landing before you move across." :
                !p.Seen ? "Outside sight. Send a scout to refresh this report." :
                "A break removes all units still on the failed section.",PlacingBridge ? Mint : threat ? Amber : Quiet);
            RosterLine(top+81,p.Warning>0 ? "Move units to a landing before the deck falls." :
                p.Open ? (!target ? "You need a clear view of the centre to breach." :
                    guns.Count==0 ? "Select armed mobile units to breach the crossing." :
                    "A breach order directs the selected guns to this crossing.") :
                own ? "Stop the worker to cancel. Committed alloy is lost." :
                planned!=0 ? "Cancel that plan entry to change the assigned worker." :
                !unloaded ? "Select an unloaded worker to build from its bank." :
                worker==null ? $"You need {price} alloy to start work." :
                PlacingBridge ? "Click inside the strip to build. Right-click or Esc cancels." :
                choose ? $"Choose a site for worker #{worker.Id}. Completing it fixes the location." :
                v.Layout.Wilds && fresh && p.Built ? $"Restore the foundations at {BridgePosition(v.Layout,y)} of Main." :
                "The crossing opens only when work finishes.",Quiet);
            var builder=worker==null ? new List<int>() : new List<int>{worker.Id};
            if (choose) BridgeChoiceButtons(v,span,builder,build);
            else
            {
                ui.Button(new Rect(30,473,258,38),breach ? $"Breach {PassageName(span)}   ·   {guns.Count}" : "Breach",
                    ()=>PassageOrder(Maneuver.Breach,span,guns),enabled:CanCommand && breach,size:15);
                ui.Button(new Rect(296,473,258,38),build ? $"{job} with #{worker!.Id}" : job,
                    ()=>PassageOrder(Maneuver.Engineer,span,builder),enabled:CanCommand && build,size:15);
            }
            if (held==0) RosterLine(532,"No routes held. An unsafe detour stops the unit for new orders.",Quiet,14);
            else
            {
                int id=next==0 ? first : next;
                ui.Button(new Rect(30,524,524,38),$"{held} held   ·   No safe route   ·   Select #{id} for new orders",()=>
                {
                    var now=view;
                    if (crossingsOpen && now!=null && RidgeSelection.Find(now,id)?.RouteHeld==true) SelectContact(id);
                },size:15);
            }
        }
    }
}
