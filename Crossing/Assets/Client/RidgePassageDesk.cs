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

        private static string PassageName(RidgeMap map,int span) => map.FreeSpans && span>=2 ?
            $"Field {span-1}" : span switch
        {
            0=>"Main", 1=>"Bypass", 2=>map.FreePlacement ? "Field" : "Middle",
            RidgeMap.SouthSite=>map.FreePlacement ? "Extra A" : "South",
            RidgeMap.NorthSite=>map.FreePlacement ? "Extra B" : "North", _=>"Crossing"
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

        private int BridgeAssignment(DuelView v,int worker)
        {
            for (int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                if ((p.Side==v.Seat && p.Builder==worker) || PlannedEngineer(i)==worker) return i;
            }
            return -1;
        }

        // A second order from the same group should not pull its first
        // engineer off a deck when another eligible worker can take the job.
        // Keep the ordinary, explicit reassignment option and its warning.
        private Contact? BridgeCrew(DuelView v,RidgeBridgePermit permit,out bool unloaded,out int replaces)
        {
            // A chosen reach can help rank a group. Once the preview opens,
            // the command stays bound to the exact worker on the button.
            Contact? Crew(ISet<int> ids,out bool empty)
            {
                if (permit.ChooseSite && !PlacingBridge && bridgeFocus.HasValue)
                {
                    var near=permit.SelectAt(v.Units,ids,bridgeFocus.Value,out empty);
                    if (near!=null) return near;
                }
                return permit.Select(v.Units,ids,out empty);
            }
            var first=Crew(selected,out unloaded);
            replaces=-1;
            if (first==null) return null;
            replaces=BridgeAssignment(v,first.Id);
            if (replaces<0 || selected.Count==1) return first;
            var free=new HashSet<int>(selected);
            for (int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                if (p.Side==v.Seat) free.Remove(p.Builder);
                free.Remove(PlannedEngineer(i));
            }
            var next=Crew(free,out _);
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
            crossing=v.Passages.FindIndex(p=>p.Seen && p.Warning>0);
            if (crossing>=0) return;
            foreach (var c in v.Units)
                if (c.Seat==v.Seat && selected.Contains(c.Id) && (uint)c.Span<v.Passages.Length)
                { crossing=c.Span; return; }
            if (v.Layout.FreeSpans)
            {
                int next=RidgeBridgePermit.NextSpan(v,PlannedSpans());
                crossing=next>=0 && v.Units.Exists(c=>c.Seat==v.Seat && selected.Contains(c.Id) &&
                    RidgeBridgePermit.Builder(c.Kind)) ? next : 0;
                return;
            }
            if (v.Layout.FreeBanks && v.Units.Exists(c=>c.Seat==v.Seat && selected.Contains(c.Id) &&
                    c.Kind is Hull.Cradle or Hull.Shuttle))
                for (int i=2;i<v.Passages.Length;i++)
                    if (!v.Passages[i].Open && !PanelPermit(v,i).LimitReached) { crossing=i; return; }
            crossing=0;
        }

        private static bool InSpanRange(DuelView v,Contact c,int x,int y,int range)
        {
            if (v.Layout.WorldScale) return RidgeTargeting.Within(v.Layout,c,x,y,range);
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
                if (!SendField(new Directive(action,id,span))) break;
                sent++;
            }
            if (sent>0) Acknowledge($"{PassageName(v.Layout,span)}   ·   {sent} of {actors.Count} orders requested.");
        }

        private string PassageReport(DuelView v,int i)
        {
            var p=v.Passages[i];
            int planned=PlannedEngineer(i);
            if (v.Layout.FreePlacement && NewSpan(i) && !p.Built && p.Builder==0 && planned==0)
            {
                if (v.Layout.FreeSpans) return "New crossing   ·   Choose both landings";
                var permit=PanelPermit(v,i);
                string option=permit.LimitReached ? "Limit reached" :
                    v.Layout.TryBridgeSite(i,v.Layout.MainY,out _) ? "Choose on the river" : "No room in survey";
                return $"{PassageName(v.Layout,i)}   ·   No footing reported   ·   {option}";
            }
            string source=p.Builder>0 ? (p.Side==v.Seat ? BridgeBuilderName(v,p.Builder) : "Rival at work") :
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
            string rating=p.Cable ? "  ·  "+CableRating : "";
            string row=$"{PassageName(v.Layout,i)}{site}  ·  {source}  ·  {state}{rating}";
            if (ui.LabelWidth(row,PassageSize(row),true)>524)
                row=row.Replace("Last seen ","Seen ").Replace("   "," ").Replace("  "," ");
            return row;
        }

        private static int PassageSize(string summary)=>summary.Length>60 ? 14 : 15;

        private void PassagePins(DuelView v)
        {
            // Use the same local placement and exclusion rectangles as the
            // unit tags. These captions do not take clicks away from the deck.
            var scene=ridge;
            if (scene==null) return;
            spanTags.Clear();
            for (int j=0;j<v.Passages.Length;j++)
            {
                int i=(crossing+j)%v.Passages.Length;
                if ((PlacingBridge && i==crossing) || ((RidgeMap.IsOuter(i) || v.Layout.FreePlacement && NewSpan(i)) && !v.Passages[i].Built &&
                    v.Passages[i].Builder==0 && PlannedEngineer(i)==0)) continue;
                var anchor=RidgeField.SpanPoint(v.Layout,RidgeLayout.OriginX,GuideBridgeY(v,i));
                if (!ui.Project(scene.Lens,anchor,out var point)) continue;
                var p=v.Passages[i];
                Color tint=!p.Seen ? Quiet : p.Warning>0 ? Coral : p.Open ? Mint : Amber;
                string status=PlannedEngineer(i)!=0 ? " plan" : p.Builder>0 ? " work" : !p.Seen ? " ?" :
                    p.Warning>0 ? " !" : !p.Open ? " gap" : "";
                int width=v.Layout.FreePlacement && RidgeMap.IsOuter(i) ? 108 : 86;
                RidgeTag(spanTags,i,point,6,PassageName(v.Layout,i)+status,width,tint,true,i==crossing);
            }
        }

        private bool ShowCrossingsCard(DuelView v)=>crossingsOpen && v.Passages.Length==v.Layout.SpanCount;

        private List<int>? PrepareCrossingsCard(DuelView v)
        {
            if(!ShowCrossingsCard(v)) return null;
            var choices=PassageChoices(v);
            if(!choices.Contains(crossing)) { ClearBridgeSite(); crossing=0; }
            if(PlacingBridge && !CheckBridgeWorker(v)) ClearBridgeSite();
            return choices;
        }

        private void DrawCrossings(DuelView v,List<int>? choices)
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
            int danger=v.Passages.FindIndex(p=>p.Seen && p.Warning>0);
            bool damaged=v.Passages.Exists(p=>p.Seen && p.Open && p.Health<p.Maximum);
            string title=danger>=0 ? PassageName(v.Layout,danger)+" falling" : held>0 ? held==1 ? "1 route held" : $"{held} routes held" :
                damaged ? "Bridge damaged" : "";
            CommandTab(CommandTool.Crossings,Shortcut(RidgeKey.Crossings),"Crossings",ToggleCrossings,crossingsOpen,title,title.Length>0);
            if (choices==null) return;
            int span=crossing,centre=RidgeLayout.OriginX,y=ReportedBridgeY(v,span);
            var p=v.Passages[span];
            var permit=PanelPermit(v,span);
            bool fresh=permit.FieldDeck,target=RidgeBridgePermit.Target(v,span);
            bool choose=permit.ChooseSite,limited=permit.LimitReached;
            bool room=!choose || v.Layout.FreeSpans || BridgeReaches(v.Layout,span).Length>0;
            if (choose && !limited && room) DrawBridgeSurvey(v);
            PassagePins(v);
            ui.Card(RosterCard);
            RosterLine(172,"River crossings",White,18,true);
            if (v.Layout.Wilds)
            {
                int cap=RidgeBridgePermit.Limit(v.Layout,v.Config);
                ui.Fit(new Rect(174,168,222,34),$"{(v.Layout.FreePlacement ? "Extras" : "North + South")}   {permit.OuterCount} known / {cap}",15,
                    permit.OuterCount>=cap ? Amber : Quiet,align:TextAnchor.MiddleRight);
            }
            ui.Button(new Rect(410,168,144,34),choose ? "View banks" : "View span",()=>
            {
                if (view!=null) ViewBridgeSite(view,span);
            },enabled:room,size:15,binding:new HudTarget(span,choose ? 1 : 0));
            int top=PassageRows(v,choices);
            int price=permit.Alloy,duration=permit.Ticks;
            int planned=PlannedEngineer(span),exposed=0,attacking=0;
            bool threat=false,unavailable=false;
            var guns=new List<int>();
            var worker=BridgeCrew(v,permit,out bool unloaded,out int replaces);
            string need="";
            bool located=!choose || p.Builder!=0 || planned!=0;
            if (PlacingBridge)
            {
                located=BridgePreview(v,out y);
                replaces=BridgeAssignment(v,bridgeWorker);
            }
            else if (located && choose) y=GuideBridgeY(v,span);
            foreach (var u in v.Units)
            {
                if (u.Health<=0 || u.BuildTicks!=0) continue;
                if (u.Seat!=v.Seat)
                {
                    if (located && (p.Seen || PlacingBridge) && RidgeStanding.Armed(u.Kind) &&
                        InSpanRange(v,u,centre,y,v.Config.Reach(u.Kind))) threat=true;
                    continue;
                }
                double lane=v.Layout.FreeSpans && p.Built ? v.Layout.SpanYAt(span,u.X) : y;
                if (located && Math.Abs(u.X-centre)<=RidgeMap.GapHalf(span) &&
                    Math.Abs(u.Y-lane)<=v.Layout.LaneClearance(span) && RidgeStats.Mobile(u.Kind)) exposed++;
                if (u.State==Work.Breach && u.Span==span) { attacking++; continue; }
                if (!selected.Contains(u.Id)) continue;
                if (!p.Open && worker==null && need.Length==0) need=permit.Requirement(u);
                if (RidgeBridgePermit.Gun(u)) guns.Add(u.Id);
                if (permit.UnavailableAtBank(u)) unavailable=true;
            }
            bool own=permit.Assigned;
            bool build=planned==0 && worker!=null && !limited && room;
            bool breach=target && guns.Count>0;
            string job=fresh && !p.Built ? "Build" : "Restore";
            string report=p.Warning>0 ? p.Seen ? $"Move off the failing section now.   {exposed} of yours at risk." :
                "Last report warned of collapse. Scout again for current conditions." :
                p.Open ? $"Breach    ·    {attacking} assigned    ·    {exposed} of yours on the break section" :
                own ? $"{job}   ·   Agreed time on site {JobTime(p.Total)}" :
                $"{job}    ·    Current quote {price} alloy    ·    {JobTime(duration)} on site";

            RosterLine(top,report,p.Warning>0 ? Amber : White,15,true,
                p.Open && p.Warning==0 ? $"Breach · {attacking} assigned · {exposed} of yours on the break section" : "");
            if (own)
            {
                var crew=RidgeSelection.Find(v,p.Builder);
                int heldFee=crew?.PaidAlloy??0;
                string hp=crew==null ? "" : $"   ·   {crew.Health}/{crew.Maximum} HP";
                string stage=crew?.Standby==Standby.Unsafe ?
                    (heldFee>0 ? $"On hold   ·   {heldFee} alloy reserved" : $"Paused   ·   {JobTime(p.Left)} left") :
                    p.Left==p.Total ? (heldFee>0 ? $"En route   ·   {heldFee} alloy reserved" : "En route") :
                    $"Paid   ·   {(p.Total-p.Left)*100/Math.Max(1,p.Total)}% built   ·   {JobTime(p.Left)} left";
                RosterLine(top+27,$"{BridgeBuilderName(v,p.Builder)}{hp}    ·    {stage}",Mint);
            }
            else if (choose && !limited && planned==0 && (PlacingBridge || p.Builder==0))
                DrawBridgeRange(v,top+27);
            else RosterLine(top+27,p.Builder>0 ? "Opposing crew building at the crossing." :
                planned!=0 ? $"{BridgeBuilderName(v,planned)} assigned in your plan." :
                p.Warning>0 ? v.Layout.WorldScale ? "Direct orders may enter this failing span." :
                    "New routes avoid the threatened section." :
                p.Open ? $"At zero HP the evacuation window is {JobTime(v.Config.CollapseTicks)}." :
                limited ? "Check the other permits for a repair or another site." :
                "Alloy is reserved on dispatch and spent when work begins.",Quiet);
            bool conflict=PlacingBridge && located && !BridgeAvailable(v,y);
            if (conflict) need=BridgeRequirement(v,y);
            var assigned=own ? RidgeSelection.Find(v,p.Builder) : null;
            bool paused=assigned?.Standby==Standby.Unsafe;
            RosterLine(top+54,limited ? "Bridge limit reached. Existing projects and repairs can continue." :
                PlacingBridge ? BridgePreviewLabel(v) :
                paused ? (assigned?.Kind==Hull.Shuttle ? "Check the kiln, survey and both landings to resume." :
                    "Clear both landings to resume work.") :
                build && replaces>=0 ? $"Reassigning #{worker!.Id} cancels their {PassageName(v.Layout,replaces)} order." :
                threat ? "A visible enemy weapon covers the centre." :
                unavailable ? RidgeStanding.Reason(Standby.NoLane)+". Check the crossing before retrying." :
                planned!=0 ? "No alloy reserved until the plan is sent and accepted." :
                p.Cable ? $"{CableRating}   ·   Light traffic only." :
                choose ? "Green shows terrain fit. Alloy is spent when work begins." :
                own ? "Scout the far landing before you move across." :
                !p.Seen ? "Outside sight. Send a scout to refresh this report." :
                "A break removes all units still on the failed section.",
                conflict ? Coral : PlacingBridge ? Mint : paused || limited || threat || unavailable || replaces>=0 ? Amber : Quiet);
            RosterLine(top+81,p.Warning>0 ? "Move units to a landing before the deck falls." :
                p.Open ? (!target ? "You need a clear view of the centre to breach." :
                    guns.Count==0 ? "Select armed mobile units to breach the crossing." :
                    "A breach order directs the selected guns to this crossing.") :
                own ? p.Left==p.Total ? "Stop returns alloy only if received before work starts." :
                    "Stop cancels this job. Alloy spent at the bank is lost." :
                limited ? (v.Layout.FreePlacement ? "Field is separate. A lost bridge keeps its permit for repairs." :
                    "Middle is separate. A broken outer bridge keeps its permit.") :
                planned!=0 ? "Cancel that plan entry to change the assigned crew." :
                !room ? "Choose another permit or check again after obstacles are cleared." :
                need.Length>0 ? need :
                conflict ? "Check your other orders or choose a different position." :
                PlacingBridge && replaces>=0 ? $"Reassigning #{bridgeWorker} cancels their {PassageName(v.Layout,replaces)} order." :
                PlacingBridge && threat ? "A visible enemy may cover this position. Check the landings." :
                PlacingBridge ? (planning ? "Click to plan. No alloy reserved before orders are accepted." :
                    "Click to order. Check both landings. Right-click or Esc cancels.") :
                !unloaded ? (fresh && v.Layout.FreeBanks ? "Select an unloaded worker or bridge rig." :
                    "Select an unloaded worker to build from its bank.") :
                worker==null ? $"You need {price} alloy to start work." :
                worker.Kind==Hull.Shuttle ? $"{CableRating}   ·   Survey both landings with a Thimble." :
                choose ? $"{BridgeBuilderName(v,worker.Id)}   ·   First deck fixes the location." :
                v.Layout.Wilds && fresh && p.Built ? $"Restore the foundations at {BridgePosition(v.Layout,y)} of Main." :
                "The crossing opens only when work finishes.",
                PlacingBridge && (threat || replaces>=0 || conflict) ? Amber : Quiet);
            if (choose) BridgeChoiceButtons(v,span,worker?.Id??0,build);
            else
            {
                var builder=worker==null ? new List<int>() : new List<int>{worker.Id};
                ui.Button(new Rect(30,473,258,38),breach ? $"Breach {PassageName(v.Layout,span)}   ·   {guns.Count}" : "Breach",
                    ()=>PassageOrder(Maneuver.Breach,span,guns,v.ConfigRevision),enabled:CanCommand && breach,size:15,
                    binding:new HudTarget(span,revision:v.ConfigRevision,sighting:OrderGroup(guns)));
                ui.Button(new Rect(296,473,258,38),build ? $"{job} with #{worker!.Id}" : job,
                    ()=>PassageOrder(Maneuver.Engineer,span,builder,v.ConfigRevision),enabled:CanCommand && build,size:15,
                    binding:new HudTarget(worker?.Id??0,target:span,revision:v.ConfigRevision));
            }
            if (held==0) RosterLine(532,v.Layout.WorldScale ?
                "Direct travel accepts visible risks. Choose cautious travel in Orders   O." :
                "No routes held. An unsafe detour stops the unit for new orders.",Quiet,14);
            else
            {
                int id=next==0 ? first : next;
                ui.Button(new Rect(30,524,524,38),$"{held} held   ·   Check route   ·   Select #{id} for new orders",()=>
                {
                    var now=view;
                    if (crossingsOpen && now!=null && RidgeSelection.Find(now,id)?.RouteHeld==true) SelectContact(id);
                },size:15,binding:new HudTarget(id));
            }
        }
    }
}
