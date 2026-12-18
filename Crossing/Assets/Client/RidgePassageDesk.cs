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
            0=>"Main", 1=>"Bypass", 2=>"Middle",
            RidgeMap.SouthSite=>"South", RidgeMap.NorthSite=>"North", _=>"Crossing"
        };

        private static bool NewSpan(int span) => RidgeBridgePermit.IsField(span);

        private int PlannedEngineer(int span)
        {
            foreach (var row in plans)
                foreach (var d in row.Orders)
                    if ((d.Action is Maneuver.Engineer or Maneuver.SiteBridge) && d.X==span) return d.Unit;
            return 0;
        }

        private RidgeBridgePermit PanelPermit(DuelView v,int span)
        {
            int pending=0;
            if (planning)
                for (int i=0;i<v.Passages.Length;i++)
                    if (i!=span && PlannedEngineer(i)>0) pending|=1<<i;
            return RidgeBridgePermit.Preview(v,span,pending);
        }

        // A second order from the same group should not pull its first
        // engineer off a deck when another eligible worker can take the job.
        // Keep the ordinary, explicit reassignment option and its warning.
        private Contact? BridgeCrew(DuelView v,RidgeBridgePermit permit,out bool unloaded,out int replaces)
        {
            var first=permit.Select(v.Units,selected,out unloaded);
            replaces=-1;
            if (first==null) return null;
            for (int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                if ((p.Side==v.Seat && p.Builder==first.Id) || PlannedEngineer(i)==first.Id) { replaces=i; break; }
            }
            if (replaces<0 || selected.Count==1) return first;
            var free=new HashSet<int>(selected);
            for (int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                if (p.Side==v.Seat) free.Remove(p.Builder);
                free.Remove(PlannedEngineer(i));
            }
            var next=permit.Select(v.Units,free,out _);
            if (next==null) return first;
            replaces=-1;
            return next;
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

        private static bool InSpanRange(DuelView v,Contact c,int x,int y,int range)
        {
            long dx=c.X-x,dy=c.Y-y;
            return dx*dx+dy*dy<=(long)range*range && v.Layout.FireLine(c.X,c.Y,x,y);
        }

        private static bool PassageAllowed(DuelView v,Contact u,Directive d) =>
            u.Id==d.Unit && RidgeBridgePermit.Allows(v,d);

        // Bind the gesture to exactly the IDs in the button's preview.
        // Neither delayed clicks nor plan replay may substitute another crew.
        private void PassageOrder(Maneuver action,int span,List<int> actors,int revision)
        {
            var v=view;
            if (v==null || !CanCommand || !crossingsOpen || span!=crossing || actors.Count==0) return;
            if (action==Maneuver.Engineer && (revision!=v.ConfigRevision || PlannedEngineer(span)!=0))
            { Notice("The crossing quote or plan changed. Check the order again."); return; }
            foreach (int id in actors)
            {
                if (!selected.Contains(id) || !RidgeBridgePermit.Allows(v,new Directive(action,id,span)))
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

        private string PassageReport(DuelView v,int i)
        {
            var p=v.Passages[i];
            int planned=PlannedEngineer(i);
            string source=p.Builder>0 ? (p.Side==v.Seat ? $"Your worker #{p.Builder}" : "Rival at work") :
                p.Seen ? "In sight" : p.LastSeen<0 ? "Opening survey" :
                $"Last seen {JobTime(Math.Max(0,v.Tick-p.LastSeen))} ago";
            string state=p.Warning>0 ? (p.Seen ? "Collapse in "+JobTime(p.Warning) : "Collapse warning") :
                p.Open ? $"Open   {p.Health}/{p.Maximum} HP" : planned!=0 ? $"Plan #{planned}" :
                p.Builder>0 ? "Assigned" :
                p.Built || !NewSpan(i) ? "Down" :
                RidgeMap.IsOuter(i) && PanelPermit(v,i).LimitReached ? "Limit reached" :
                v.Layout.Wilds ? (RidgeMap.IsOuter(i) ? "Choose site" : "Independent site") : "Gap";
            string site=v.Layout.Wilds && NewSpan(i) && (p.Built || p.Builder>0 || planned!=0)
                ? "   "+BridgePosition(v.Layout,GuideBridgeY(v,i)) : "";
            return $"{PassageName(i)}{site}   ·   {source}   ·   {state}";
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
                if ((PlacingBridge && i==crossing) || (RidgeMap.IsOuter(i) && !v.Passages[i].Built &&
                    v.Passages[i].Builder==0 && PlannedEngineer(i)==0)) continue;
                var anchor=RidgeField.SpanPoint(v.Layout,RidgeLayout.OriginX,GuideBridgeY(v,i));
                if (!ui.Project(scene.Lens,anchor,out var point)) continue;
                var p=v.Passages[i];
                Color tint=!p.Seen ? Quiet : p.Warning>0 ? Coral : p.Open ? Mint : Amber;
                string status=PlannedEngineer(i)!=0 ? " plan" : p.Builder>0 ? " work" : !p.Seen ? " ?" :
                    p.Warning>0 ? " !" : !p.Open ? " gap" : "";
                RidgeTag(spanTags,i,point,6,PassageName(i)+status,86,tint,true,i==crossing);
            }
        }

        private void DrawCrossings(DuelView v)
        {
            ObserveBridgeOrder(v);
            if (v.Passages.Length!=v.Layout.SpanCount) return;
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
                damaged ? "Bridge damaged" : "";
            CommandTab(CommandTool.Crossings,"K","Crossings",ToggleCrossings,crossingsOpen,title,title.Length>0);
            if (!crossingsOpen) return;
            if ((uint)crossing>=v.Passages.Length) { ClearBridgeSite(); crossing=0; }
            var card=new Rect(16,158,554,422);
            if (PlacingBridge && !CheckBridgeWorker(v)) ClearBridgeSite();
            int span=crossing,centre=RidgeLayout.OriginX,y=ReportedBridgeY(v,span);
            var p=v.Passages[span];
            var permit=PanelPermit(v,span);
            bool fresh=permit.FieldDeck,target=RidgeBridgePermit.Target(v,span);
            bool choose=permit.ChooseSite,limited=permit.LimitReached;
            if (choose && !limited) DrawBridgeSurvey(v);
            PassagePins(v,card);
            ui.Card(card);
            RosterLine(172,"River crossings",White,18,true);
            if (v.Layout.Wilds)
                ui.Fit(new Rect(174,168,222,34),$"North + South   {permit.OuterCount} known / {v.Config.OuterLimit}",15,
                    permit.OuterCount>=v.Config.OuterLimit ? Amber : Quiet,align:TextAnchor.MiddleRight);
            ui.Button(new Rect(410,168,144,34),choose ? "View banks" : "View span",()=>
            {
                if (view!=null) ViewBridgeSite(view,span);
            },size:15);
            int spacing=v.Layout.Wilds ? 31 : 38;
            for (int i=0;i<v.Passages.Length;i++)
            {
                int index=i;
                ui.Button(new Rect(30,213+spacing*i,524,v.Layout.Wilds ? 28 : 34),PassageReport(v,i),()=>
                {
                    if (!CanCommand || !crossingsOpen || view==null || index>=view.Passages.Length) return;
                    ClearBridgeSite();
                    crossing=index;
                    painted=Sheet.None;
                },active:i==crossing,size:15);
            }
            int price=permit.Alloy,duration=permit.Ticks;
            int planned=PlannedEngineer(span),exposed=0,attacking=0;
            bool threat=false,unavailable=false;
            var guns=new List<int>();
            var worker=BridgeCrew(v,permit,out bool unloaded,out int replaces);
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
                if (RidgeBridgePermit.Gun(u)) guns.Add(u.Id);
                if (permit.UnavailableAtBank(u)) unavailable=true;
            }
            bool own=permit.Assigned;
            bool build=planned==0 && worker!=null && !limited;
            bool breach=target && guns.Count>0;
            string job=fresh && !p.Built ? "Build" : "Restore";
            string report=p.Warning>0 ? p.Seen ? $"Move off the failing section now.   {exposed} of yours at risk." :
                "Last report warned of collapse. Scout again for current conditions." :
                p.Open ? $"Breach    ·    {attacking} assigned    ·    {exposed} of yours on the break section" :
                own ? $"{job}   ·   Agreed time on site {JobTime(p.Total)}" :
                $"{job}    ·    Current quote {price} alloy    ·    {JobTime(duration)} on site";
            int top=213+spacing*v.Passages.Length;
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
            RosterLine(top+54,limited ? "Outer limit reached. Existing projects and repairs can continue." :
                PlacingBridge ? BridgePreviewLabel(v) :
                build && replaces>=0 ? $"Reassigning #{worker!.Id} cancels their {PassageName(replaces)} order." :
                threat ? "A visible enemy weapon covers the centre." :
                unavailable ? RidgeStanding.Reason(Standby.NoLane)+". Check the crossing before retrying." :
                planned!=0 ? "No alloy reserved until the plan is sent and accepted." :
                choose ? "Alloy is reserved on dispatch and spent at the bank." :
                own ? "Scout the far landing before you move across." :
                !p.Seen ? "Outside sight. Send a scout to refresh this report." :
                "A break removes all units still on the failed section.",
                PlacingBridge ? Mint : limited || threat || unavailable || replaces>=0 ? Amber : Quiet);
            RosterLine(top+81,p.Warning>0 ? "Move units to a landing before the deck falls." :
                p.Open ? (!target ? "You need a clear view of the centre to breach." :
                    guns.Count==0 ? "Select armed mobile units to breach the crossing." :
                    "A breach order directs the selected guns to this crossing.") :
                own ? p.Left==p.Total ? "Stop returns alloy only if received before work starts." :
                    "Stop cancels this job. Alloy spent at the bank is lost." :
                limited ? "Middle is separate. A broken outer bridge keeps its permit." :
                planned!=0 ? "Cancel that plan entry to change the assigned worker." :
                !unloaded ? "Select an unloaded worker to build from its bank." :
                worker==null ? $"You need {price} alloy to start work." :
                PlacingBridge ? "Click inside the strip to build. Right-click or Esc cancels." :
                choose ? $"Choose a site for worker #{worker.Id}. Completing it fixes the location." :
                v.Layout.Wilds && fresh && p.Built ? $"Restore the foundations at {BridgePosition(v.Layout,y)} of Main." :
                "The crossing opens only when work finishes.",Quiet);
            if (choose) BridgeChoiceButtons(v,span,worker?.Id??0,build);
            else
            {
                var builder=worker==null ? new List<int>() : new List<int>{worker.Id};
                ui.Button(new Rect(30,473,258,38),breach ? $"Breach {PassageName(span)}   ·   {guns.Count}" : "Breach",
                    ()=>PassageOrder(Maneuver.Breach,span,guns,v.ConfigRevision),enabled:CanCommand && breach,size:15);
                ui.Button(new Rect(296,473,258,38),build ? $"{job} with #{worker!.Id}" : job,
                    ()=>PassageOrder(Maneuver.Engineer,span,builder,v.ConfigRevision),enabled:CanCommand && build,size:15);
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
