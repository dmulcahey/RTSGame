#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using static Crossing.FieldHud;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private const string FreeBridgeHint="Click each bank   ·   N enters both Y values   ·   Enter orders   ·   Right-click cancels";
        private (int West,int East)? pinnedSpan;
        private (int Bank,int Y)? firstBank;

        private int PlannedSpans()
        {
            int used=0;
            foreach (var row in plans)
                foreach (var d in row.Orders)
                    if (d.Action==Maneuver.SiteBridge && (uint)d.X<RidgeMap.MaxPassages) used|=1<<d.X;
            return used;
        }

        private List<int> PassageChoices(DuelView v)
        {
            var rows=new List<int>();
            int used=PlannedSpans();
            for (int i=0;i<v.Passages.Length;i++)
            {
                var p=v.Passages[i];
                if ((!v.Layout.FreePlacement && i<=RidgeMap.NorthSite) || !NewSpan(i) || p.Built || p.Builder>0 || (used&(1<<i))!=0)
                    rows.Add(i);
            }
            if (v.Layout.FreePlacement)
            {
                int next=RidgeBridgePermit.NextSpan(v,used);
                if (next>=0) rows.Insert(Math.Min(2,rows.Count),next);
            }
            return rows;
        }

        private int PassageRows(DuelView v,List<int> rows)
        {
            const int spacing=31;
            bool pages=rows.Count>5;
            int start=pages ? Math.Max(0,rows.IndexOf(crossing))/4*4 : 0;
            int count=pages ? Math.Min(rows.Count-start,4) : rows.Count;
            void Choose(int index)
            {
                var now=view;
                if (!CanCommand || !crossingsOpen || now==null || now.ConfigRevision!=v.ConfigRevision ||
                    now.Seat!=v.Seat || !PassageChoices(now).Contains(index)) return;
                ClearBridgeSite();
                crossing=index;
                painted=Sheet.None;
            }
            if (pages)
            {
                int previous=rows[(start==0 ? rows.Count : start)-1],next=rows[start+count==rows.Count ? 0 : start+count];
                ui.Button(new Rect(30,209,136,27),"Previous",()=>Choose(previous),size:14,binding:new HudTarget(previous));
                ui.Fit(new Rect(168,209,245,27),$"{start+1}–{start+count} of {rows.Count}",14,White,
                    align:TextAnchor.MiddleCenter);
                ui.Button(new Rect(416,209,138,27),"Next",()=>Choose(next),size:14,binding:new HudTarget(next));
            }
            for (int row=0;row<count;row++)
            {
                int index=rows[start+row];
                string summary=PassageReport(v,index);
                ui.Button(new Rect(30,213+spacing*(row+(pages ? 1 : 0)),524,28),
                    summary,()=>Choose(index),active:index==crossing,size:PassageSize(summary),binding:new HudTarget(index));
            }
            return 213+spacing*(pages ? 5 : count);
        }

        private static int SpanMiddle(int west,int east)=>west+(east-west)/2;
        private static int FarEnd(Directive d)=>(d.Flags&OrderFlags.Exact)!=0 ? d.Y2 : d.Y;
        private (int West,int East) ReportedSpan(DuelView v,int slot)
        {
            var p=v.Passages[slot];
            if (planning && !p.Built)
                foreach (var row in plans)
                    foreach (var d in row.Orders)
                        if (d.Action==Maneuver.SiteBridge && d.X==slot) return (d.Y,FarEnd(d));
            return p.Builder>0 && (p.Side==v.Seat || p.Seen) ? (p.Y,p.FarY) :
                (v.Layout.SpanNearY(slot),v.Layout.SpanFarY(slot));
        }

        // Project onto the public reach, including occupied
        // ground. A blocked straight span does not rule out an angled pair.
        private bool BankPoint(DuelView v,Vector2 pixel,out int bank,out int y)
        {
            bank=y=0;
            if (ridge==null || !ridge.Lens.pixelRect.Contains(pixel) ||
                !ui.Actual(BridgeGuideArea).Contains(ui.HudPixel(pixel))) return false;
            var map=v.Layout;
            var ray=ridge.InputRay(pixel);
            if (ray.direction.y>=-.001f) return false;
            foreach (var reach in map.BridgeShores)
            {
                int level=map.DeckHeight(reach.Min);
                float distance=(level*.001f-ray.origin.y)/ray.direction.y;
                if (distance<0 || distance>(ridge.Borrowed?.Far ?? ridge.Lens.farClipPlane)) continue;
                var hit=ValleyScene.RayPoint(ray, distance);
                int at=map.MainY-Mathf.RoundToInt(hit.z*1000);
                float dx=hit.x*1000-(map.SpanX(crossing)-RidgeLayout.OriginX);
                if (at<reach.Min || at>reach.Max || map.DeckHeight(at)!=level ||
                    Mathf.Abs(dx)>map.SpanHalfLength(crossing)+RidgeMap.BridgeHalfWidth) continue;
                bank=dx<0 ? 0 : 1;
                y=at;
                return true;
            }
            return false;
        }

        private bool SpanPreview(DuelView v,out int west,out int east)
        {
            if (pinnedSpan.HasValue) { (west,east)=pinnedSpan.Value; return true; }
            west=east=0;
            if (bridgeOverHud || !BankPoint(v,bridgePointer,out _,out int y)) return false;
            west=firstBank?.Bank==0 ? firstBank.Value.Y : y;
            east=firstBank?.Bank==1 ? firstBank.Value.Y : y;
            return true;
        }

        private void PinSpan(int west,int east)
        {
            pinnedSpan=(west,east);
            firstBank=null;
            bridgeFocus=SpanMiddle(west,east);
            ridge?.CameraPath.InspectSpan(crossing,west,east);
        }

        private string SpanIssue(DuelView v,int west,int east)
        {
            string issue=v.Layout.BridgeIssue(crossing,west,east,v);
            if (issue.Length>0) return issue;
            var actor=RidgeSelection.Find(v,bridgeWorker);
            if (actor==null || actor.Seat!=v.Seat || !selected.Contains(actor.Id)) return "Select the same crew.";
            issue=PanelPermit(v,crossing).Requirement(actor,west,east);
            if (issue.Length>0) return issue;
            if (planning)
                foreach (var row in plans)
                    foreach (var d in row.Orders)
                        if (d.Action==Maneuver.SiteBridge && d.Unit!=bridgeWorker && d.X!=crossing &&
                            RidgeMap.DecksOverlap(d.Y,FarEnd(d),west,east)) return "Another planned deck overlaps this span.";
            return RidgeBridgePermit.Allows(v,RidgeBridgePermit.Place(bridgeWorker,crossing,west,east)) ?
                "" : "Check the crew, bridge limit and alloy.";
        }

        private void OrderSpan(DuelView v,int west,int east)
        {
            if (!PlacingBridge || view!=v || !CheckBridgeWorker(v)) { ClearBridgeSite(); return; }
            string problem=SpanIssue(v,west,east);
            if (problem.Length!=0) { Notice(problem); return; }
            var d=RidgeBridgePermit.Place(bridgeWorker,crossing,west,east);
            if (!SendField(d)) return;
            ClearBridgeSite();
            painted=Sheet.None;
            Acknowledge($"{BridgeBuilderName(v,d.Unit)}   ·   West {west}   ·   East {east} mm");
            if (!planning) { bridgeRequest=d; bridgeNotice=message; }
        }

        private void AimSpan(DuelView v,Vector2 pixel,bool blocked)
        {
            bridgePointer=pixel;
            bridgeOverHud=blocked;
            if (!dispatchEdge.HasValue && keys.Down(RidgeKey.Unpin)) { pinnedSpan=null; firstBank=null; return; }
            if (ConfirmPoint)
            {
                if (SpanPreview(v,out int west,out int east)) OrderSpan(v,west,east);
                else Notice(FreeBridgeHint);
                return;
            }
            if (blocked || !TargetLeft) return;
            if (!BankPoint(v,pixel,out int bank,out int y))
            { Notice("Point to the river or either bank."); return; }
            pinnedSpan=null;
            if (!firstBank.HasValue || firstBank.Value.Bank==bank)
                firstBank=(bank,y);
            else
            {
                int at=firstBank.Value.Y;
                pinnedSpan=bank==1 ? (at,y) : (y,at);
                firstBank=null;
            }
        }

        private void SpanButtons(DuelView v,int span)
        {
            var selectedPair=pinnedSpan;
            int owner=bridgeWorker;
            bool ready=selectedPair.HasValue && SpanIssue(v,selectedPair.Value.West,selectedPair.Value.East).Length==0;
            ui.Button(new Rect(30,473,118,38),"Start over",()=>{ pinnedSpan=null; firstBank=null; },size:15);
            ui.Button(new Rect(155,473,266,38),planning ? "Plan span   Enter" : "Order span   Enter",()=>
            {
                if (selectedPair.HasValue && pinnedSpan==selectedPair && bridgeWorker==owner && span==crossing && view!=null)
                    OrderSpan(view,selectedPair.Value.West,selectedPair.Value.East);
            },primary:ready,enabled:ready,size:15,
                binding:new HudTarget(owner,span,selectedPair?.West??0,selectedPair?.East??0,v.ConfigRevision));
            ui.Button(new Rect(428,473,126,38),"Cancel   Esc",CancelBridgePreview,size:15);
        }
    }
}
