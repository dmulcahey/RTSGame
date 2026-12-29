#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private int bridgeWorker,bridgeChoice,bridgeRevision;
        private int? bridgeFocus;
        private Vector2 bridgePointer;
        private bool bridgeOverHud;
        private bool PlacingBridge=>crossingsOpen && bridgeWorker>0 && crossing==bridgeChoice;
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
                SpanMiddle(p.Y,p.FarY) : v.Layout.SpanY(i);
        }
        private static string BridgeBuilderName(DuelView v,int id)
        {
            var actor=RidgeSelection.Find(v,id);
            return (actor==null ? "Crew" : RidgeDesigns.Name(v.Own,actor.Kind))+" #"+id;
        }

        private string BridgeRequirement(DuelView v) =>
            SpanPreview(v,out int west,out int east) ? SpanIssue(v,west,east) : "Choose both landings.";

        private static string CableRating => $"{RidgeMap.CableHalfWidth*.002f:0.##} m cable";
        private int GuideBridgeY(DuelView v,int i)
        {
            if (planning && !v.Passages[i].Built)
                foreach (var row in plans)
                    foreach (var d in row.Orders)
                        if (d.Action==Maneuver.SiteBridge && d.X==i) return SpanMiddle(d.Y,FarEnd(d));
            return ReportedBridgeY(v,i);
        }

        private static string BridgePosition(RidgeMap map,int span,int y)=>
            $"X {map.SpanX(span)*.001:0.#}, Y {y*.001:0.#} m";

        private void DrawBridgeRange(DuelView v,int top)
        {
            var band=v.Layout.BridgeBand(crossing);
            string hint=PlacingBridge ? pinnedSpan.HasValue ? "Enter confirms. Click a landing to choose a new pair." :
                firstBank.HasValue ? "Now click the opposite landing. Enter accepts the preview." :
                "Click either landing first. N enters both Y coordinates." :
                $"Choose both landings   ·   Y {band.Min} to {band.Max} mm";
            RosterLine(top,hint,White,15);
        }

        private void ClearBridgeSite()
        {
            pinnedSpan=null;
            firstBank=null;
            bridgeWorker=0;
            bridgeFocus=null;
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
                if (permit.ChooseSite && permit.CanSelect(worker))
                    return true;
            }
            Notice("Site selection ended. Check the crew, crossing and available alloy.");
            return false;
        }

        private void ViewBridgeSite(DuelView v,int span)
        {
            if (!CanCommand || !crossingsOpen || span!=crossing || (uint)span>=v.Passages.Length) return;
            var pair=ReportedSpan(v,span);
            if (PlacingBridge && SpanPreview(v,out int west,out int east)) pair=(west,east);
            ridge?.CameraPath.InspectSpan(span,pair.West,pair.East);
        }

        private void BeginBridgeSite(int span,int worker,int revision,bool preview=false)
        {
            var v=view;
            if (!CanCommand || v==null || !crossingsOpen || crossing!=span ||
                (uint)span>=v.Passages.Length || revision!=v.ConfigRevision) return;
            CancelBuild();
            bridgeWorker=worker;
            bridgeChoice=span;
            bridgeRevision=revision;
            bridgeOverHud=true;
            if (!CheckBridgeWorker(v)) { ClearBridgeSite(); return; }
            var crew=RidgeSelection.Find(v,worker);
            if (crew==null) { ClearBridgeSite(); return; }
            if (preview && PanelPermit(v,span).SuggestedLanding(crew,out int proposed,out int other)) PinSpan(proposed,other);
            else
            {
                var pair=ReportedSpan(v,span);
                bridgeFocus=SpanMiddle(pair.West,pair.East);
                ridge?.CameraPath.InspectSpan(span,pair.West,pair.East);
                if (preview) Notice("Choose both landings manually. No supported pair found.");
            }
            painted=Sheet.None;
        }

        private Rect BridgeGuideArea=>Rect.MinMaxRect(0,RosterCard.y-4,ui.W,MarkerArea.yMax);

        private bool BridgePreview(DuelView v,out int y)
        {
            bool aimed=SpanPreview(v,out int west,out int east);
            y=SpanMiddle(west,east);
            return aimed;
        }

        private bool BridgeAvailable(DuelView v) => BridgeRequirement(v).Length==0;

        private string BridgePreviewLabel(DuelView v)
        {
            if (!SpanPreview(v,out int west,out int east)) return firstBank.HasValue ?
                $"First end at Y {firstBank.Value.Y} mm. Choose the other landing." : "Aim inside the surveyed reach.";
            double run=v.Layout.BridgeAnchor(crossing,1).X-v.Layout.BridgeAnchor(crossing,0).X;
            double length=Math.Sqrt(run*run+(double)(east-west)*(east-west));
            double heading=90+Math.Atan2(east-west,run)*180/Math.PI;
            return $"West {west}   ·   East {east} mm   ·   {length*.001:0.###} m   ·   {heading:0.0}°";
        }

        private bool BridgeSiteInput(DuelView v,Vector2 pixel,bool blocked)
        {
            if (!PlacingBridge) return false;
            dragging=false;
            if (TargetRight) { CancelBridgePreview(); return true; }
            if(!CheckBridgeWorker(v)) { ClearBridgeSite(); return true; }
            AimSpan(v,pixel,blocked);
            return true;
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
            SpanButtons(v,span);
        }

        private string? bridgeNotice;
        private Directive bridgeRequest;

        // A socket write cannot confirm a job. Report only this seat's own
        // assignment or a visible result, never a competing hidden claim.
        private void ObserveBridgeOrder(DuelView v)
        {
            if (bridgeNotice==null) return;
            var d=bridgeRequest;
            if (!ReferenceEquals(message,bridgeNotice) || (uint)d.X>=v.Passages.Length)
            { bridgeNotice=null; return; }
            var p=v.Passages[d.X];
            if (p.Builder==d.Unit && p.Side==v.Seat && p.Y==d.Y && p.FarY==FarEnd(d))
                Notice($"{BridgeBuilderName(v,d.Unit)} assigned   ·   {PassageName(v.Layout,d.X)} at {BridgePosition(v.Layout,d.X,SpanMiddle(d.Y,FarEnd(d)))}.");
            else if (p.Open && p.Seen && v.Layout.SpanNearY(d.X)==d.Y && v.Layout.SpanFarY(d.X)==FarEnd(d))
                Notice($"{PassageName(v.Layout,d.X)} is open at {BridgePosition(v.Layout,d.X,SpanMiddle(d.Y,FarEnd(d)))}.");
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
                    if (band.Min==band.Max) { Stroke(left,band.Min,right,band.Max,Mint,2); return; }
                    Stroke(left,band.Min,left,band.Max,Mint,4);
                    Stroke(right,band.Min,right,band.Max,Mint,4);
                    Stroke(left,band.Min,right,band.Min,Mint,2);
                    Stroke(left,band.Max,right,band.Max,Mint,2);
                }
                // A fully obstructed straight lane does not rule out a skew.
                // Draw the envelope separately from confirmed straight pairs.
                var envelope=m.BridgeBand(crossing);
                Stroke(left,envelope.Min,left,envelope.Max,Quiet,2);
                Stroke(right,envelope.Min,right,envelope.Max,Quiet,2);
                foreach (var reach in BridgeReaches(m,crossing)) Outline(reach);
                if (!aimed) return;
                Color guide=PlacingBridge && !BridgeAvailable(v) ? Coral : Amber;
                Color flank=guide;
                flank.a=.65f;
                int half=m.FullHalfWidth(crossing);
                int near,far;
                if (PlacingBridge) SpanPreview(v,out near,out far);
                else (near,far)=ReportedSpan(v,crossing);
                void Border(int width,Color tint)
                {
                    double skew=(double)(far-near)/(right-left);
                    int dy=(int)Math.Round(width/Math.Sqrt(1+skew*skew)),dx=(int)Math.Round(-dy*skew);
                    Stroke(left-dx,near-dy,right-dx,far-dy,tint,2);
                    Stroke(left+dx,near+dy,right+dx,far+dy,tint,2);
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
                for (int bank=0;bank<2;bank++)
                {
                    var p=Project(bank==0 ? left : right,bank==0 ? near : far);
                    if (p.z<=lens.nearClipPlane) continue;
                    ui.Fill(Center(Point(p),13),Ink);
                    ui.Edge(Center(Point(p),13),guide,3);
                }
            }
            finally { GUI.EndGroup(); }
        }
    }
}
