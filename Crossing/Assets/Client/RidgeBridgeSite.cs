#nullable enable
using System;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private int bridgeWorker,bridgeChoice,bridgeRevision;
        private int? bridgeNudge;
        private Vector2 bridgePointer;
        private bool bridgeOverHud;
        private bool PlacingBridge=>crossingsOpen && bridgeWorker>0 && crossing==bridgeChoice;
        private const string BridgeSiteHint="Click between the marked banks to build. Adjust with ← / → and press Enter. Right-click or Esc cancels.";
        private static int ReportedBridgeY(DuelView v,int i)
        {
            var p=v.Passages[i];
            return p.Builder>0 && (p.Side==v.Seat || p.Seen) ? p.Y : v.Layout.SpanY(i);
        }
        private int GuideBridgeY(DuelView v,int i)
        {
            if (planning && !v.Passages[i].Built)
                foreach (var row in plans)
                    foreach (var d in row.Orders)
                        if (d.Action==Maneuver.SiteBridge && d.X==i) return d.Y;
            return ReportedBridgeY(v,i);
        }

        private static string BridgePosition(RidgeMap map,int y)=>
            $"{Math.Abs(map.MainY-y)*.001f:0.###} m {(y<map.MainY ? "N" : "S")}";

        private static string BridgeRange(RidgeMap map,int i)
        {
            var band=map.BridgeBand(i);
            var (near,far)=band.Min<map.MainY ? (band.Max,band.Min) : (band.Min,band.Max);
            return $"{PassageName(i)} strip   ·   {BridgePosition(map,near)} to {BridgePosition(map,far)} of Main";
        }

        private void ClearBridgeSite()
        {
            bridgeWorker=0;
            bridgeNudge=null;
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
                { Notice("Outer limit reached. No new site ordered."); return false; }
                if (permit.ChooseSite && permit.CanSelect(worker)) return true;
            }
            Notice("Site selection ended. Check your worker, the crossing and available alloy.");
            return false;
        }

        private void ViewBridgeSite(DuelView v,int span)
        {
            if (!CanCommand || !crossingsOpen || span!=crossing || (uint)span>=v.Passages.Length) return;
            // An uncommitted proposal belongs to this player. Never use a
            // rival's last route or an old placement to move the camera.
            int? proposal=PlacingBridge ? bridgeNudge :
                planning && PlannedEngineer(span)!=0 ? GuideBridgeY(v,span) : (int?)null;
            ridge?.CameraPath.InspectSpan(span,proposal);
        }

        private void BeginBridgeSite(int span,int worker,int revision,bool midpoint=false)
        {
            var v=view;
            if (!CanCommand || v==null || !crossingsOpen || crossing!=span || !v.Layout.Wilds ||
                (uint)span>=v.Passages.Length || revision!=v.ConfigRevision) return;
            CancelBuild();
            bridgeWorker=worker;
            bridgeChoice=span;
            bridgeRevision=revision;
            bridgeOverHud=true;
            if (!CheckBridgeWorker(v)) { ClearBridgeSite(); return; }
            if (midpoint) bridgeNudge=v.Layout.Survey.SpanY(span);
            ViewBridgeSite(v,span);
            painted=Sheet.None;
        }

        // Walkable ground picks reject water. Intersect the straight surveyed
        // channel at deck height instead. Never snap an invalid click to land.
        private bool BridgeHit(RidgeMap map,int span,Camera lens,Vector2 pixel,out int y)
        {
            y=0;
            if (!lens.pixelRect.Contains(pixel)) return false;
            var ray=lens.ScreenPointToRay(pixel);
            var band=map.BridgeBand(span);
            var deck=new Plane(Vector3.up,Vector3.up*(map.DeckHeight(band.Min)*.001f));
            if (ray.direction.y>=0 || !deck.Raycast(ray,out float depth)) return false;
            var hit=ray.GetPoint(depth);
            if (Mathf.Abs(hit.x)*1000>RidgeLayout.Bank+.5f ||
                hit.z*1000<map.MainY-band.Max-.5f || hit.z*1000>map.MainY-band.Min+.5f) return false;
            y=map.MainY-Mathf.RoundToInt(hit.z*1000);
            return map.CanBridge(span,y);
        }

        private bool BridgePreview(DuelView v,out int y)
        {
            if (bridgeNudge.HasValue) { y=bridgeNudge.Value; return v.Layout.CanBridge(crossing,y); }
            y=0;
            return !bridgeOverHud && ridge!=null && BridgeHit(v.Layout,crossing,ridge.Lens,bridgePointer,out y);
        }

        private string BridgePreviewLabel(DuelView v)=>BridgePreview(v,out int y)
            ? $"Worker #{bridgeWorker}   ·   {BridgePosition(v.Layout,y)} of Main   ·   Amber line"
            : $"Worker #{bridgeWorker}   ·   Aim inside the green strip or adjust below.";

        private void ShiftBridgeSite(DuelView v,int direction)
        {
            if (!PlacingBridge || !CanCommand || view!=v) return;
            if (!CheckBridgeWorker(v)) { ClearBridgeSite(); return; }
            var band=v.Layout.BridgeBand(crossing);
            if (!BridgePreview(v,out int from)) from=v.Layout.Survey.SpanY(crossing);
            int y=Math.Clamp(from+direction*500,band.Min,band.Max);
            if (v.Layout.CanBridge(crossing,y)) bridgeNudge=y;
        }

        private bool BridgeSiteInput(DuelView v,Vector2 pixel,bool blocked)
        {
            if (!PlacingBridge) return false;
            dragging=false;
            if (Input.GetMouseButtonDown(1)) { CancelBridgePreview(); return true; }
            if (!blocked && pixel!=bridgePointer) bridgeNudge=null;
            bridgePointer=pixel;
            bridgeOverHud=blocked;
            if (Input.GetKeyDown(KeyCode.LeftArrow)) ShiftBridgeSite(v,-1);
            else if (Input.GetKeyDown(KeyCode.RightArrow)) ShiftBridgeSite(v,1);
            else if (!blocked && Input.GetMouseButtonDown(0)) ConfirmBridgeSite(v,pixel);
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (BridgePreview(v,out int y)) IssueBridgeSite(v,y);
                else Notice(BridgeSiteHint);
            }
            return true;
        }

        private bool ConfirmBridgeSite(DuelView v,Vector2 pixel)
        {
            if (!PlacingBridge || ridge==null || ui.Hit(new Vector2(pixel.x,Screen.height-pixel.y),false)) return false;
            if (BridgeHit(v.Layout,crossing,ridge.Lens,pixel,out int y)) return IssueBridgeSite(v,y);
            Notice("Outside the surveyed strip. Click between the marked banks or press Esc.");
            return false;
        }

        private void BridgeChoiceButtons(DuelView v,int span,int worker,bool available)
        {
            if (!PlacingBridge)
            {
                bool ready=available && worker>0;
                ui.Button(new Rect(30,473,258,38),"Preview midpoint",
                    ()=>BeginBridgeSite(span,worker,v.ConfigRevision,midpoint:true),enabled:CanCommand && ready,size:15);
                string label=ready ? $"{PassageName(span)} site   ·   #{worker}…" : "Choose site…";
                ui.Button(new Rect(296,473,258,38),label,
                    ()=>BeginBridgeSite(span,worker,v.ConfigRevision),primary:ready,enabled:CanCommand && ready,size:15);
                return;
            }
            ui.Button(new Rect(30,473,114,38),"←  0.5 m north",()=>ShiftBridgeSite(view!,-1),size:14);
            ui.Button(new Rect(150,473,114,38),"0.5 m south  →",()=>ShiftBridgeSite(view!,1),size:14);
            int? chosen=bridgeNudge;
            ui.Button(new Rect(270,473,189,38),chosen.HasValue ? "Build at "+BridgePosition(v.Layout,chosen.Value) : "Build after adjustment",
                ()=>{
                    if (chosen.HasValue && bridgeNudge==chosen && view!=null) IssueBridgeSite(view,chosen.Value);
                },primary:chosen.HasValue,enabled:chosen.HasValue,size:14);
            ui.Button(new Rect(465,473,89,38),"Cancel",CancelBridgePreview,size:15);
        }

        private string? bridgeNotice;
        private Directive bridgeRequest;

        private bool IssueBridgeSite(DuelView v,int y)
        {
            if (!PlacingBridge || view!=v || !CheckBridgeWorker(v)) { ClearBridgeSite(); return false; }
            var d=new Directive(Maneuver.SiteBridge,bridgeWorker,crossing,y);
            var band=v.Layout.BridgeBand(crossing);
            if (y<band.Min || y>band.Max || !RidgeBridgePermit.Allows(v,d))
            { Notice("That site is outside the permit. Choose a marked position."); return false; }
            if (!Send(d)) return false;
            ClearBridgeSite();
            painted=Sheet.None;
            Acknowledge($"Worker #{d.Unit}   ·   Requested {PassageName(d.X)} at {BridgePosition(v.Layout,d.Y)} of Main.");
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
            if (p.Builder==d.Unit && p.Side==v.Seat && p.Y==d.Y)
                Notice($"Worker #{d.Unit} assigned   ·   {PassageName(d.X)} at {BridgePosition(v.Layout,d.Y)} of Main.");
            else if (p.Open && p.Seen && v.Layout.SpanY(d.X)==d.Y)
                Notice($"{PassageName(d.X)} is open at {BridgePosition(v.Layout,d.Y)} of Main.");
            else if (Time.unscaledTime>=until)
                Notice("Bridge order unconfirmed. Check the worker, route and alloy before retrying.");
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
            var area=new Rect(0,154,ui.W,ui.H-292);
            GUI.BeginGroup(ui.Actual(area));
            try
            {
                Vector3 Project(int x,int at)=>lens.WorldToScreenPoint(RidgeField.SpanPoint(m,x,at));
                Vector2 Point(Vector3 p)=>new Vector2(p.x,Screen.height-p.y)/Scale-area.position;
                void Stroke(int a,int b,int c,int d,Color color,float width)
                {
                    var p=Project(a,b);
                    var q=Project(c,d);
                    if (p.z<=lens.nearClipPlane || q.z<=lens.nearClipPlane) return;
                    Line(Point(p),Point(q),color,width);
                }
                int left=RidgeLayout.OriginX-RidgeLayout.Bank,right=RidgeLayout.OriginX+RidgeLayout.Bank;
                void Outline((int Min,int Max) band)
                {
                    Stroke(left,band.Min,left,band.Max,Mint,4);
                    Stroke(right,band.Min,right,band.Max,Mint,4);
                    Stroke(left,band.Min,right,band.Min,Mint,2);
                    Stroke(left,band.Max,right,band.Max,Mint,2);
                }
                Outline(m.BridgeBand(crossing));
                if (!aimed) return;
                Color flank=Amber;
                flank.a=.65f;
                Stroke(left,y-RidgeLayout.LaneHalfWidth,right,y-RidgeLayout.LaneHalfWidth,flank,1);
                Stroke(left,y+RidgeLayout.LaneHalfWidth,right,y+RidgeLayout.LaneHalfWidth,flank,1);
                Stroke(left,y,right,y,Ink,7);
                Stroke(left,y,right,y,Amber,3);
                for (int bank=0;bank<2;bank++)
                {
                    var p=Project(bank==0 ? west : east,y);
                    if (p.z<=lens.nearClipPlane) continue;
                    ui.Fill(Center(Point(p),13),Ink);
                    ui.Edge(Center(Point(p),13),Amber,3);
                }
            }
            finally { GUI.EndGroup(); }
        }
    }
}
