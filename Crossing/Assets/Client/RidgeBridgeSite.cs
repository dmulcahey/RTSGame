#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private int bridgeWorker,bridgeChoice,bridgeRevision;
        private int? bridgeNudge,bridgeFocus;
        private Vector2 bridgePointer;
        private bool bridgeOverHud;
        private bool PlacingBridge=>crossingsOpen && bridgeWorker>0 && crossing==bridgeChoice;
        private const string BridgeSiteHint="Click between the marked banks or use ← / → and Enter   ·   Right-click or Esc cancels";
        private RidgeMap? bridgeSurvey;
        private int bridgeSlot;
        private (int Min,int Max)[] bridgeReaches=Array.Empty<(int,int)>();
        private readonly Plane[] bridgeFrustum=new Plane[6];

        // Keep only the ranges in this seat's immutable survey. A new report
        // may reveal foundations or buildings, including while K is open.
        private (int Min,int Max)[] BridgeReaches(RidgeMap map,int span)
        {
            if (!ReferenceEquals(bridgeSurvey,map) || bridgeSlot!=span)
            {
                bridgeSurvey=map;
                bridgeSlot=span;
                bridgeReaches=map.BridgeRanges(span);
            }
            return bridgeReaches;
        }

        private static int ReportedBridgeY(DuelView v,int i)
        {
            var p=v.Passages[i];
            return p.Builder>0 && (p.Side==v.Seat || p.Seen) ?
                v.Layout.FreePlacement ? SpanMiddle(p.Y,p.FarY) : p.Y : v.Layout.SpanY(i);
        }
        private static string BridgeBuilderName(DuelView v,int id)
        {
            var actor=RidgeSelection.Find(v,id);
            return (actor==null ? "Crew" : RidgeDesigns.Name(v.Own,actor.Kind))+" #"+id;
        }

        private string BridgeRequirement(DuelView v,int y)
        {
            if (v.Layout.FreePlacement && SpanPreview(v,out int west,out int east)) return SpanIssue(v,west,east);
            var actor=RidgeSelection.Find(v,bridgeWorker);
            return actor==null ? "" : PanelPermit(v,crossing).Requirement(actor,y);
        }

        private static string CableRating => $"{RidgeMap.CableHalfWidth*.002f:0.##} m cable";
        private int GuideBridgeY(DuelView v,int i)
        {
            if (planning && !v.Passages[i].Built)
                foreach (var row in plans)
                    foreach (var d in row.Orders)
                        if (d.Action==Maneuver.SiteBridge && d.X==i) return SpanMiddle(d.Y,FarEnd(d));
            return ReportedBridgeY(v,i);
        }

        private static string BridgePosition(RidgeMap map,int y)=>
            $"{Math.Abs(map.MainY-y)*.001f:0.###} m {(y<map.MainY ? "N" : "S")}";

        private int CameraLatitude(RidgeMap map) =>
            ridge==null ? map.MainY : map.MainY-Mathf.RoundToInt(ridge.CameraPath.SurveyCentre.z*1000);

        private int ReachIndex(DuelView v,(int Min,int Max)[] ranges)
        {
            int y=PlacingBridge && BridgePreview(v,out int site) ? site : CameraLatitude(v.Layout);
            if (!v.Layout.TryBridgeSite(crossing,y,out int at)) return -1;
            return Array.FindIndex(ranges,r=>at>=r.Min && at<=r.Max);
        }

        private void DrawBridgeRange(DuelView v,int top)
        {
            if (v.Layout.FreePlacement)
            {
                string hint=PlacingBridge ? pinnedSpan.HasValue ? "Enter confirms. Click a bank to choose a new pair." :
                    firstBank.HasValue ? $"Now click the {(firstBank.Value.Bank==0 ? "east" : "west")} bank. Enter accepts the preview." :
                    "Click either bank first. N enters both Y coordinates." : "Choose both banks, or use the suggested straight span.";
                RosterLine(top,hint,White,15);
                return;
            }
            var ranges=BridgeReaches(v.Layout,crossing);
            int index=ReachIndex(v,ranges);
            if (index<0) { RosterLine(top,"No space for both landings in the current survey.",Amber); return; }
            var r=ranges[index];
            string extent=BridgePosition(v.Layout,r.Min);
            if (r.Max!=r.Min) extent+=" to "+BridgePosition(v.Layout,r.Max);
            string text=$"Reach {index+1}/{ranges.Length}   ·   {extent} of Main";
            if (ranges.Length==1) { RosterLine(top,text,Quiet); return; }
            ui.Fit(new Rect(103,top,378,26),text,15,White,align:TextAnchor.MiddleCenter);
            int span=crossing;
            void Visit(int step)
            {
                var now=view;
                if (now==null || !CanCommand || !crossingsOpen || crossing!=span ||
                    (uint)span>=now.Passages.Length || now.ConfigRevision!=v.ConfigRevision) return;
                var permit=PanelPermit(now,span);
                if (!permit.ChooseSite || permit.LimitReached) return;
                var next=ranges[(index+step+ranges.Length)%ranges.Length];
                int y=next.Min+(next.Max-next.Min)/2;
                if (!now.Layout.CanBridge(span,y)) return;
                bridgeFocus=y;
                if (PlacingBridge) bridgeNudge=y;
                ridge?.CameraPath.InspectSpan(span,y);
            }
            HudTarget Reach(int step)
            {
                var next=ranges[(index+step+ranges.Length)%ranges.Length];
                return new HudTarget(span,step,next.Min,next.Max,v.ConfigRevision);
            }
            ui.Button(new Rect(30,top,70,26),"Prev",()=>Visit(-1),size:14,binding:Reach(-1));
            ui.Button(new Rect(484,top,70,26),"Next",()=>Visit(1),size:14,binding:Reach(1));
        }

        private void ClearBridgeSite()
        {
            pinnedSpan=null;
            firstBank=null;
            bridgeWorker=0;
            bridgeFocus=bridgeNudge=null;
        }

        private void CancelBridgePreview()
        {
            if (!PlacingBridge) return;
            CancelBuild();
            Notice("Site selection cancelled. No bridge order sent.");
        }

        private bool CheckBridgeWorker(DuelView v)
        {
            var worker=RidgeSelection.Find(v,bridgeWorker);
            if (CanCommand && PlacingBridge && bridgeRevision==v.ConfigRevision &&
                worker!=null && selected.Contains(worker.Id) && (uint)crossing<v.Passages.Length &&
                PlannedEngineer(crossing)==0)
            {
                var permit=PanelPermit(v,crossing);
                if (permit.LimitReached)
                { Notice("Bridge limit reached. No new site ordered."); return false; }
                if (permit.ChooseSite && permit.CanSelect(worker) &&
                    (v.Layout.FreePlacement || BridgeReaches(v.Layout,crossing).Length>0))
                    return true;
            }
            Notice("Site selection ended. Check the crew, crossing and available alloy.");
            return false;
        }

        // Automatic focus may seek a nearby straight span. An explicit
        // two-bank proposal always retains its exact endpoints instead.
        private static int FieldFocus(RidgeMap map,int span,int preferred)
        {
            if (map.TryBridgeSite(span,preferred,out int at)) return at;
            // A skew deck can fit even if every straight span is blocked.
            var bank=map.BridgeShores[0];
            return Math.Clamp(preferred,bank.Min,bank.Max);
        }

        private void ViewBridgeSite(DuelView v,int span)
        {
            if (!CanCommand || !crossingsOpen || span!=crossing || (uint)span>=v.Passages.Length) return;
            var p=v.Passages[span];
            if (v.Layout.FreePlacement && NewSpan(span))
            {
                var pair=ReportedSpan(v,span);
                if (PlacingBridge && SpanPreview(v,out int west,out int east))
                    pair=(west,east);
                else if (!p.Built && p.Builder==0 && PlannedEngineer(span)==0)
                {
                    int at=FieldFocus(v.Layout,span,bridgeFocus??CameraLatitude(v.Layout));
                    pair=(at,at);
                }
                ridge?.CameraPath.InspectSpan(span,pair.West,pair.East);
                return;
            }
            int? proposal=null;
            if (NewSpan(span) && !p.Built)
            {
                if (PlacingBridge && bridgeNudge.HasValue && v.Layout.CanBridge(span,bridgeNudge.Value)) proposal=bridgeNudge;
                else if (planning && PlannedEngineer(span)!=0) proposal=GuideBridgeY(v,span);
                else if (p.Builder>0 && (p.Side==v.Seat || p.Seen))
                {
                    // A visible worker retains their location even if a
                    // newly observed obstacle now prevents a fresh order.
                    ridge?.CameraPath.InspectSpan(span);
                    return;
                }
                else if (bridgeFocus.HasValue && v.Layout.CanBridge(span,bridgeFocus.Value)) proposal=bridgeFocus;
                else
                {
                    var worker=PlacingBridge ? RidgeSelection.Find(v,bridgeWorker) :
                        BridgeCrew(v,PanelPermit(v,span),out _,out _);
                    if (worker!=null && PanelPermit(v,span).SuggestedLanding(worker,out int at)) proposal=at;
                    else if (v.Layout.TryBridgeSite(span,CameraLatitude(v.Layout),out int y)) proposal=y;
                }
                // SpanY for an empty permit is not a usable location.
                if (!proposal.HasValue || !v.Layout.CanBridge(span,proposal.Value))
                { Notice("No confirmed position here. Check the current survey."); return; }
            }
            ridge?.CameraPath.InspectSpan(span,proposal);
        }

        private void BeginBridgeSite(int span,int worker,int revision,bool preview=false)
        {
            var v=view;
            if (!CanCommand || v==null || !crossingsOpen || crossing!=span ||
                (uint)span>=v.Passages.Length || revision!=v.ConfigRevision) return;
            int? focus=bridgeFocus;
            CancelBuild();
            bridgeWorker=worker;
            bridgeChoice=span;
            bridgeRevision=revision;
            bridgeOverHud=true;
            if (!CheckBridgeWorker(v)) { ClearBridgeSite(); return; }
            var crew=RidgeSelection.Find(v,worker);
            if (v.Layout.FreePlacement && crew!=null)
            {
                if (preview && PanelPermit(v,span).SuggestedLanding(crew,out int proposed)) PinSpan(proposed,proposed);
                else
                {
                    bridgeFocus=FieldFocus(v.Layout,span,focus??crew.Y);
                    ridge?.CameraPath.InspectSpan(span,bridgeFocus);
                    if (preview) Notice("Choose the two landings manually. No straight suggestion here.");
                }
                painted=Sheet.None;
                return;
            }
            int site;
            if (crew==null || !(preview || !focus.HasValue ? PanelPermit(v,span).SuggestedLanding(crew,out site) :
                v.Layout.TryBridgeSite(span,focus.Value,out site)))
            { ClearBridgeSite(); Notice("No space for both landings in the current survey."); return; }
            bridgeFocus=site;
            if (preview) bridgeNudge=site;
            ridge?.CameraPath.InspectSpan(span,site);
            painted=Sheet.None;
        }

        private Rect BridgeGuideArea=>Rect.MinMaxRect(0,RosterCard.y-4,ui.W,MarkerArea.yMax);

        // Water is not a walking target. Intersect every reported level and
        // pick the nearest painted reach. Never shift a click onto valid land.
        private bool BridgeHit(RidgeMap map,int span,Camera lens,Vector2 pixel,out int y)
        {
            y=0;
            if (!lens.pixelRect.Contains(pixel) ||
                !ui.Actual(BridgeGuideArea).Contains(ui.HudPixel(pixel))) return false;
            var ray=ridge!.InputRay(pixel);
            if (ray.direction.y>=0) return false;
            float nearest=float.PositiveInfinity;
            foreach (var reach in BridgeReaches(map,span))
            {
                var plane=new Plane(Vector3.up,Vector3.up*(map.DeckHeight(reach.Min)*.001f));
                if (!plane.Raycast(ray,out float depth) || depth>=nearest) continue;
                var hit=ValleyScene.RayPoint(ray, depth);
                float dx=hit.x*1000-(map.SpanX(span)-RidgeLayout.OriginX);
                if (Mathf.Abs(dx)>map.SpanHalfLength(span)+.5f) continue;
                int at=map.MainY-Mathf.RoundToInt(hit.z*1000);
                if (at<reach.Min || at>reach.Max || !map.BridgeCoordinate(span,at) || !map.CanBridge(span,at)) continue;
                nearest=depth;
                y=at;
            }
            return nearest<float.PositiveInfinity;
        }

        private bool BridgePreview(DuelView v,out int y)
        {
            if (v.Layout.FreePlacement)
            {
                bool aimed=SpanPreview(v,out int west,out int east);
                y=SpanMiddle(west,east);
                return aimed;
            }
            if (bridgeNudge.HasValue) { y=bridgeNudge.Value; return v.Layout.CanBridge(crossing,y); }
            y=0;
            return !bridgeOverHud && ridge!=null && BridgeHit(v.Layout,crossing,ridge.Lens,bridgePointer,out y);
        }

        private bool BridgeAvailable(DuelView v,int y)
        {
            if (v.Layout.FreePlacement) return SpanPreview(v,out int west,out int east) && SpanIssue(v,west,east).Length==0;
            return RidgeBridgePermit.Allows(v,new Directive(Maneuver.SiteBridge,bridgeWorker,crossing,y));
        }

        private string BridgePreviewLabel(DuelView v)
        {
            if (v.Layout.FreePlacement)
            {
                if (!SpanPreview(v,out int west,out int east)) return firstBank.HasValue ?
                    $"First end at Y {firstBank.Value.Y} mm. Choose the opposite bank." : "Aim at the river or either bank.";
                double run=2*v.Layout.SpanHalfLength(crossing);
                double length=Math.Sqrt(run*run+(double)(east-west)*(east-west));
                double heading=90+Math.Atan2(east-west,run)*180/Math.PI;
                return $"West {west}   ·   East {east} mm   ·   {length*.001:0.###} m   ·   {heading:0.0}°";
            }
            if (!BridgePreview(v,out int y)) return bridgeNudge.HasValue ?
                "Survey changed. Adjust the position before ordering." :
                $"{BridgeBuilderName(v,bridgeWorker)}   ·   Aim between the green banks.";
            string state=!BridgeAvailable(v,y) ? "Unavailable" :
                RidgeSelection.Find(v,bridgeWorker)?.Kind==Hull.Shuttle ? CableRating : "Proposed";
            return $"{BridgeBuilderName(v,bridgeWorker)}   ·   {BridgePosition(v.Layout,y)} of Main   ·   {state}";
        }

        private void ShiftBridgeSite(DuelView v,int direction)
        {
            if (!PlacingBridge || !CanCommand || view!=v) return;
            if (!CheckBridgeWorker(v)) { ClearBridgeSite(); return; }
            var ranges=BridgeReaches(v.Layout,crossing);
            int index=ReachIndex(v,ranges);
            if (index<0) return;
            var r=ranges[index];
            bool aimed=BridgePreview(v,out int from);
            if (!aimed) from=Math.Clamp(CameraLatitude(v.Layout),r.Min,r.Max);
            int y=Math.Clamp(from+direction*500,r.Min,r.Max);
            if (!v.Layout.CanBridge(crossing,y)) return;
            bridgeFocus=bridgeNudge=y;
            if (ridge!=null)
            {
                var point=RidgeField.SpanPoint(v.Layout,crossing,v.Layout.SpanX(crossing),y);
                if (!aimed || !ui.Project(ridge.Lens,point,out var projected) || !BridgeGuideArea.Contains(projected) ||
                    ui.Hit(projected*Scale,false)) ridge.CameraPath.InspectSpan(crossing,y);
            }
        }

        private bool BridgeSiteInput(DuelView v,Vector2 pixel,bool blocked)
        {
            if (!PlacingBridge) return false;
            dragging=false;
            if (TargetRight) { CancelBridgePreview(); return true; }
            if (v.Layout.FreePlacement) { AimSpan(v,pixel,blocked); return true; }
            if (!blocked && pixel!=bridgePointer) bridgeNudge=null;
            bridgePointer=pixel;
            bridgeOverHud=blocked;
            if (!dispatchEdge.HasValue && keys.Down(RidgeKey.PreviousSite)) ShiftBridgeSite(v,-1);
            else if (!dispatchEdge.HasValue && keys.Down(RidgeKey.NextSite)) ShiftBridgeSite(v,1);
            else if (!blocked && TargetLeft) ConfirmBridgeSite(v,pixel);
            else if (ConfirmPoint)
            {
                if (BridgePreview(v,out int y)) IssueBridgeSite(v,y);
                else Notice(BridgeSiteHint);
            }
            return true;
        }

        private bool ConfirmBridgeSite(DuelView v,Vector2 pixel)
        {
            if (!PlacingBridge || ridge==null || ui.Hit(ui.HudPixel(pixel),false)) return false;
            if (BridgeHit(v.Layout,crossing,ridge.Lens,pixel,out int y))
            {
                // A keyboard adjustment can leave the pointer over a
                // different position. Never send an unmarked coordinate.
                if (bridgeNudge.HasValue && bridgeNudge.Value!=y)
                { Notice("Press Enter for the adjusted position or move the pointer to aim again."); return false; }
                return IssueBridgeSite(v,y);
            }
            Notice("Centre outside a marked reach. Choose a clear position or press Esc.");
            return false;
        }

        private void BridgeChoiceButtons(DuelView v,int span,int worker,bool available)
        {
            if (!PlacingBridge)
            {
                bool ready=available && worker>0;
                ui.Button(new Rect(30,473,258,38),"Preview near crew",
                    ()=>BeginBridgeSite(span,worker,v.ConfigRevision,preview:true),enabled:CanCommand && ready,size:15,
                    binding:new HudTarget(worker,target:span,revision:v.ConfigRevision));
                string label=ready ? $"Choose site   ·   {BridgeBuilderName(v,worker)}" : "Choose site…";
                ui.Button(new Rect(296,473,258,38),label,
                    ()=>BeginBridgeSite(span,worker,v.ConfigRevision),primary:ready,enabled:CanCommand && ready,size:15,
                    binding:new HudTarget(worker,target:span,revision:v.ConfigRevision));
                return;
            }
            if (v.Layout.FreePlacement) { SpanButtons(v,span); return; }
            ui.Button(new Rect(30,473,114,38),"←  0.5 m north",()=>ShiftBridgeSite(view!,-1),size:14);
            ui.Button(new Rect(150,473,114,38),"0.5 m south  →",()=>ShiftBridgeSite(view!,1),size:14);
            int? chosen=bridgeNudge;
            int owner=bridgeWorker;
            bool readyHere=chosen.HasValue && BridgeAvailable(v,chosen.Value);
            ui.Button(new Rect(270,473,189,38),chosen.HasValue ? (planning ? "Plan " : "Order ")+BridgePosition(v.Layout,chosen.Value) : (planning ? "Click river to plan" : "Click river to order"),
                ()=>{
                    if (chosen.HasValue && bridgeNudge==chosen && bridgeWorker==owner && span==crossing &&
                        view!=null) IssueBridgeSite(view,chosen.Value);
                },primary:readyHere,enabled:readyHere,size:14,binding:new HudTarget(owner,span,chosen??0,revision:v.ConfigRevision));
            ui.Button(new Rect(465,473,89,38),"Cancel",CancelBridgePreview,size:15);
        }

        private string? bridgeNotice;
        private Directive bridgeRequest;

        private bool IssueBridgeSite(DuelView v,int y)
        {
            if (!PlacingBridge || view!=v || !CheckBridgeWorker(v)) { ClearBridgeSite(); return false; }
            var d=new Directive(Maneuver.SiteBridge,bridgeWorker,crossing,y);
            if (!v.Layout.CanBridge(crossing,y) || !BridgeAvailable(v,y))
            {
                string need=BridgeRequirement(v,y);
                Notice(need.Length>0 ? need : "Site unavailable. Check the terrain and other bridge orders.");
                return false;
            }
            if (!Send(d)) return false;
            ClearBridgeSite();
            painted=Sheet.None;
            Acknowledge($"{BridgeBuilderName(v,d.Unit)}   ·   Requested {PassageName(v.Layout,d.X)} at {BridgePosition(v.Layout,d.Y)} of Main.");
            if (!planning) { bridgeRequest=d; bridgeNotice=message; }
            return true;
        }

        // A socket write cannot confirm a job. Report only this seat's own
        // assignment or a visible result, never a competing hidden claim.
        private void ObserveBridgeOrder(DuelView v)
        {
            if (bridgeNotice==null) return;
            var d=bridgeRequest;
            if (!ReferenceEquals(message,bridgeNotice) || (uint)d.X>=v.Passages.Length)
            { bridgeNotice=null; return; }
            var p=v.Passages[d.X];
            if (p.Builder==d.Unit && p.Side==v.Seat && p.Y==d.Y && (!v.Layout.FreePlacement || p.FarY==FarEnd(d)))
                Notice($"{BridgeBuilderName(v,d.Unit)} assigned   ·   {PassageName(v.Layout,d.X)} at {BridgePosition(v.Layout,d.Y)} of Main.");
            else if (p.Open && p.Seen && v.Layout.SpanNearY(d.X)==d.Y && v.Layout.SpanFarY(d.X)==FarEnd(d))
                Notice($"{PassageName(v.Layout,d.X)} is open at {BridgePosition(v.Layout,d.Y)} of Main.");
            else if (Time.unscaledTime>=until)
                Notice("Bridge order unconfirmed. Check the crew, route and alloy before retrying.");
            else return;
            bridgeNotice=null;
        }

        private void DrawBridgeSurvey(DuelView v)
        {
            if (ridge==null) return;
            var lens=ridge.Lens;
            var m=v.Layout;
            int west=m.Approach(crossing,0).X,east=m.Approach(crossing,1).X;
            int y=GuideBridgeY(v,crossing);
            bool aimed=PlacingBridge ? BridgePreview(v,out y) :
                PlannedEngineer(crossing)!=0 || v.Passages[crossing].Builder>0;
            var area=BridgeGuideArea;
            GeometryUtility.CalculateFrustumPlanes(lens,bridgeFrustum);
            GUI.BeginGroup(ui.Actual(area));
            try
            {
                Vector3 Project(int x,int at)=>lens.WorldToScreenPoint(RidgeField.SpanPoint(m,crossing,x,at));
                Vector2 Point(Vector3 p)=>ui.HudPixel(p)/Scale-area.position;
                void Stroke(int a,int b,int c,int d,Color color,float width)
                {
                    // A long bank may begin behind the camera while the
                    // middle is in view. Clip in space before projection.
                    var p=RidgeField.SpanPoint(m,crossing,a,b);
                    var q=RidgeField.SpanPoint(m,crossing,c,d);
                    foreach (var plane in bridgeFrustum)
                    {
                        float start=plane.GetDistanceToPoint(p),end=plane.GetDistanceToPoint(q);
                        if (start<0 && end<0) return;
                        if (start<0) p=Vector3.Lerp(p,q,start/(start-end));
                        else if (end<0) q=Vector3.Lerp(p,q,start/(start-end));
                    }
                    Line(Point(lens.WorldToScreenPoint(p)),Point(lens.WorldToScreenPoint(q)),color,width);
                }
                int left=m.BridgeAnchor(crossing,0).X,right=m.BridgeAnchor(crossing,1).X;
                void Outline((int Min,int Max) band)
                {
                    Stroke(left,band.Min,left,band.Max,Mint,4);
                    Stroke(right,band.Min,right,band.Max,Mint,4);
                    Stroke(left,band.Min,right,band.Min,Mint,2);
                    Stroke(left,band.Max,right,band.Max,Mint,2);
                }
                foreach (var reach in BridgeReaches(m,crossing)) Outline(reach);
                if (!aimed) return;
                Color guide=PlacingBridge && !BridgeAvailable(v,y) ? Coral : Amber;
                Color flank=guide;
                flank.a=.65f;
                int half=m.FreePlacement ? RidgeMap.BridgeHalfWidth : RidgeLayout.LaneHalfWidth;
                int near=y,far=y;
                if (m.FreePlacement)
                {
                    if (PlacingBridge) SpanPreview(v,out near,out far);
                    else (near,far)=ReportedSpan(v,crossing);
                    west=left;
                    east=right;
                }
                void Border(int width,Color tint)
                {
                    double skew=(double)(far-near)/(right-left);
                    int dy=(int)Math.Round(width/Math.Sqrt(1+skew*skew)),dx=(int)Math.Round(-dy*skew);
                    Stroke(left-dx,near-dy,right-dx,far-dy,tint,2);
                    Stroke(left+dx,near+dy,right+dx,far+dy,tint,2);
                    if (!m.FreePlacement) return;
                    Stroke(left-dx,near-dy,left+dx,near+dy,tint,2);
                    Stroke(right-dx,far-dy,right+dx,far+dy,tint,2);
                }
                Border(half,flank);
                int id=PlacingBridge ? bridgeWorker : PlannedEngineer(crossing);
                if (id!=0 && RidgeSelection.Find(v,id)?.Kind==Hull.Shuttle)
                {
                    // Keep the outer landing footprint visible alongside
                    // the narrower traffic lane between the two cables.
                    Border(RidgeMap.CableHalfWidth,guide);
                }
                Stroke(left,near,right,far,Ink,7);
                Stroke(left,near,right,far,guide,3);
                for (int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var p=Project(bank==0 ? west : east,bank==0 ? near : far);
                    if (p.z<=lens.nearClipPlane) continue;
                    ui.Fill(Center(Point(p),13),Ink);
                    ui.Edge(Center(Point(p),13),guide,3);
                }
            }
            finally { GUI.EndGroup(); }
        }
    }
}
