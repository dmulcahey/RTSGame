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
        private readonly List<(Rect Box,int Id)> spanTags=new List<(Rect,int)>(RidgeMap.PassageCount);

        private static string PassageName(int span) => span switch
        {
            0=>"Main", 1=>"Bypass", 2=>"Middle", _=>"Crossing"
        };

        private static bool NewSpan(int span) => (RidgeMap.OriginalPassages & (1<<span))==0;

        private int PlannedEngineer(int span)
        {
            foreach (var row in plans)
                foreach (var d in row.Orders)
                    if (d.Action==Maneuver.Engineer && d.X==span) return d.Unit;
            return 0;
        }

        private void ToggleCrossings()
        {
            campusOpen=tacticsOpen=false;
            var v=view;
            if (!CanCommand || v==null || v.Passages.Length!=RidgeMap.PassageCount) return;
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
            return d.Action==Maneuver.Engineer && u.Kind==Hull.Worker && u.Cargo==0 && !p.Open &&
                !(p.Side==v.Seat && p.Builder>0) &&
                v.Stock+u.PaidAlloy>=v.Config.BridgePrice(v.Own,NewSpan(d.X));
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
            string source=p.Seen ? "In sight" : p.LastSeen<0 ? "Opening survey" :
                $"Last seen {JobTime(Math.Max(0,v.Tick-p.LastSeen))} ago";
            string state=p.Warning>0 ? (p.Seen ? "Collapse in "+JobTime(p.Warning) : "Collapse warning") :
                p.Open ? $"Open   {p.Health}/{p.Maximum} HP" : NewSpan(i) ? "Gap" : "Down";
            return $"{PassageName(i)}     ·     {source}     ·     {state}";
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
                var anchor=scene.Ground(RidgeLayout.OriginX,v.Layout.SpanY(i));
                if (!ui.Project(scene.Lens,anchor,out var point)) continue;
                var p=v.Passages[i];
                Color tint=!p.Seen ? Quiet : p.Warning>0 ? Coral : p.Open ? Mint : Amber;
                string status=!p.Seen ? " ?" : p.Warning>0 ? " !" : !p.Open ? " gap" : "";
                RidgeTag(spanTags,i,point,6,PassageName(i)+status,86,tint,true,i==crossing);
            }
        }

        private void DrawCrossings(DuelView v)
        {
            if (rosterOpen || ordersOpen || utilitiesOpen || v.Passages.Length!=RidgeMap.PassageCount) return;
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
            var card=new Rect(16,158,554,422);
            PassagePins(v,card);
            ui.Card(card);
            RosterLine(172,"River crossings",White,18,true);
            ui.Button(new Rect(410,168,144,34),"View span",()=>ridge?.CameraPath.InspectSpan(crossing),size:15);
            for (int i=0;i<v.Passages.Length;i++)
            {
                int index=i;
                ui.Button(new Rect(30,213+38*i,524,34),PassageReport(v,i),()=>
                {
                    if (!CanCommand || !crossingsOpen) return;
                    crossing=index;
                    painted=Sheet.None;
                },active:i==crossing,size:15);
            }
            int span=crossing,centre=RidgeLayout.OriginX,y=v.Layout.SpanY(span);
            var p=v.Passages[span];
            bool fresh=NewSpan(span),target=SpanTarget(v,span);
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
                if (u.Kind!=Hull.Worker || u.Cargo!=0) continue;
                unloaded=true;
                if (v.Stock+u.PaidAlloy<price) continue;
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
            string job=fresh ? "Build" : "Restore";
            string report=p.Warning>0 ? p.Seen ? $"Move off the failing section now.   {exposed} of yours at risk." :
                "Last report warned of collapse. Scout again for current conditions." :
                p.Open ? $"Breach    ·    {attacking} assigned    ·    {exposed} of yours on the break section" :
                $"{job}    ·    Current quote {price} alloy    ·    {JobTime(duration)} on site";
            RosterLine(329,report,p.Warning>0 ? Amber : White,15,true);
            if (own)
            {
                int heldFee=RidgeSelection.Find(v,p.Builder)?.PaidAlloy??0;
                string stage=p.Left==p.Total ? (heldFee>0 ? $"En route   ·   {heldFee} alloy reserved" : "En route") :
                    $"Building   ·   {(p.Total-p.Left)*100/Math.Max(1,p.Total)}%   ·   {JobTime(p.Left)} left";
                RosterLine(359,$"Worker #{p.Builder}    ·    {stage}",Mint);
            }
            else RosterLine(359,p.Seen && p.Builder>0 ? "Opposing worker building at the crossing." :
                planned!=0 ? $"Worker #{planned} assigned in your plan." :
                p.Warning>0 ? "New routes avoid the threatened section." :
                p.Open ? $"At zero HP the evacuation window is {JobTime(v.Config.CollapseTicks)}." :
                "Alloy is reserved on dispatch and spent when work begins.",Quiet);
            RosterLine(389,threat ? "A visible enemy weapon covers the centre." :
                !p.Seen ? "Outside sight. Send a scout to refresh this report." :
                "A break removes all units still on the failed section.",threat ? Amber : Quiet);
            RosterLine(421,p.Warning>0 ? "Move units to a landing before the deck falls." :
                p.Open ? (!target ? "You need a clear view of the centre to breach." :
                    guns.Count==0 ? "Select armed mobile units to breach the crossing." :
                    "A breach order directs the selected guns to this crossing.") :
                own ? "Stop the worker to cancel. Committed alloy is lost." :
                planned!=0 ? "Cancel that plan entry to change the assigned worker." :
                !unloaded ? "Select an unloaded worker to build from its bank." :
                worker==null ? $"You need {price} alloy to start work." : "The crossing opens only when work finishes.",Quiet);
            var builder=worker==null ? new List<int>() : new List<int>{worker.Id};
            ui.Button(new Rect(30,473,258,38),breach ? $"Breach {PassageName(span)}   ·   {guns.Count}" : "Breach",
                ()=>PassageOrder(Maneuver.Breach,span,guns),enabled:CanCommand && breach,size:15);
            ui.Button(new Rect(296,473,258,38),build ? $"{job} with #{worker!.Id}" : job,
                ()=>PassageOrder(Maneuver.Engineer,span,builder),enabled:CanCommand && build,size:15);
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
